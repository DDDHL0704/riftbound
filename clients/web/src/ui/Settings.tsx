import { useEffect, useRef, useState, type ReactNode } from "react";
import { MOTION_SPEEDS, setMotionSpeed, useMotionSpeed, type MotionSpeed } from "../game/motion";
import { setFriendOnlineAlert, setTabAlert, setTurnChime, useFriendOnlineAlert, useTabAlert, useTurnChime } from "../game/prefs";
import { cue, setAmbienceEnabled, setSoundEnabled, setSoundVolume, useAmbienceEnabled, useSoundEnabled, useSoundVolume } from "../game/sound";
import { client } from "../net/client";
import { usePrivacy, type Privacy } from "../net/privacy";
import { PasswordForm } from "./Account";
import { Seg } from "./Pickers";
import { Avatar, AvatarPicker } from "./Profile";
import { NAME_MAX, nameLength, sameName } from "../game/names";
import { noteNames, useDisplayName } from "./Name";
import { setAutoPass, setEndTurnCheck, useAutoPassPreference, useEndTurnCheckPreference } from "./table/hooks";
import { useShortcutLayer } from "./table/shortcuts";
import { TableLook } from "./TableLook";
import { useDialogFocus } from "./useDialogFocus";

/** A setting's name on the left and its control on the right. */
function Row({ label, title, children }: { label: string; title?: string; children: ReactNode }) {
  return (
    <label className="prefs__row" title={title}>
      <span>{label}</span>
      {children}
    </label>
  );
}

function Switch({ checked, disabled, onChange }: { checked: boolean; disabled?: boolean; onChange?: (on: boolean) => void }) {
  return <input type="checkbox" role="switch" className="switch" checked={checked} disabled={disabled} onChange={(e) => onChange?.(e.target.checked)} />;
}

/**
 * The player's settings, from the lobby's 设置 (12-21): the match, sound, alerts, privacy and the account. Everything
 * but privacy and the account is kept in this browser; the table's own popover (Guide.tsx) shares the match and
 * sound switches, so a change in either place is the same setting. Privacy is kept by the server (#1260): read when
 * the page opens and again after a reconnect, and each change is saved at once.
 */
export function SettingsPage({ avatarCardNo, onClose, onChanged }: { avatarCardNo: string | null; onClose: () => void; onChanged: () => void }) {
  const handle = client.state.handle;
  const autoPass = useAutoPassPreference();
  const endTurnCheck = useEndTurnCheckPreference();
  const motion = useMotionSpeed();
  const sound = useSoundEnabled();
  const volume = useSoundVolume();
  const turnChime = useTurnChime();
  const ambience = useAmbienceEnabled();
  const tabAlert = useTabAlert();
  const friendOnline = useFriendOnlineAlert();
  const [avatar, setAvatar] = useState(avatarCardNo);
  const [picking, setPicking] = useState(false);
  const [password, setPassword] = useState(false);
  const shownName = useDisplayName(handle);
  // The nickname being typed, or null while it only shows.
  const [naming, setNaming] = useState<string | null>(null);
  const [nameError, setNameError] = useState("");
  const [savingName, setSavingName] = useState(false);
  const privacy = usePrivacy(handle);
  const [privacyFailed, setPrivacyFailed] = useState(false);
  const [saving, setSaving] = useState(false);
  useEffect(() => {
    const read = () => void client.readPrivacy().then((ok) => setPrivacyFailed(!ok));
    read();
    return client.onSignedIn(read);
  }, []);
  const panel = useRef<HTMLDivElement>(null);
  useDialogFocus(panel);
  // Esc folds an open avatar list or password form first, then closes the page.
  useShortcutLayer(true, () => (naming != null ? setNaming(null) : picking ? setPicking(false) : password ? setPassword(false) : onClose()));

  // One change at a time; the switch moves when the server has saved it.
  const changePrivacy = async (change: Partial<Privacy>) => {
    setSaving(true);
    await client.setPrivacy(change);
    setSaving(false);
  };

  const length = naming == null ? 0 : nameLength(naming);
  const saveName = async () => {
    if (naming == null || length < 1 || length > NAME_MAX) return;
    setSavingName(true);
    const saved = await client.setDisplayName(naming);
    setSavingName(false);
    if ("error" in saved) return setNameError(saved.error);
    noteNames([{ handle, displayName: saved.displayName }]);
    setNaming(null);
    onChanged();
  };

  const choose = async (cardNo: string | null) => {
    if (!(await client.setAvatar(cardNo))) return;
    setAvatar(cardNo);
    setPicking(false);
    onChanged();
  };

  return (
    <div
      className="prefs"
      onClick={(e) => {
        // The lobby closes its popovers on any click; this page closes only from outside its box.
        e.stopPropagation();
        if (e.target === e.currentTarget) onClose();
      }}
    >
      <div ref={panel} className="prefs__box" role="dialog" aria-label="设置">
        <header className="prefs__head">
          <h2>设置</h2>
          <button className="btn btn--ghost btn--small" onClick={onClose}>
            关闭
          </button>
        </header>
        <div className="prefs__groups">
          <div className="prefs__col">
            <section className="prefs__group">
              <h3>对局</h3>
              <Row label="自动让过" title="对手行动后，如果你没有任何可以响应的牌或技能，自动让过">
                <Switch checked={autoPass} onChange={setAutoPass} />
              </Row>
              <Row label="结束回合前二次确认" title="还有能打的牌或能移动的单位时，结束回合要再按一次">
                <Switch checked={endTurnCheck} onChange={setEndTurnCheck} />
              </Row>
              <div className="prefs__row">
                <span>动画速度</span>
                <Seg<MotionSpeed> label="动画速度" value={motion} options={MOTION_SPEEDS} onChange={setMotionSpeed} />
              </div>
              <TableLook />
            </section>

            <section className="prefs__group">
              <h3>声音</h3>
              <Row label="音效">
                <Switch checked={sound} onChange={setSoundEnabled} />
              </Row>
              <Row label="总音量">
                <span className="prefs__range">
                  <input
                    type="range"
                    min={5}
                    max={100}
                    value={Math.round(volume * 100)}
                    disabled={!sound}
                    onChange={(e) => setSoundVolume(Number(e.target.value) / 100)}
                    onPointerUp={() => cue("score-me")}
                  />
                  <span className="muted">{Math.round(volume * 100)}%</span>
                </span>
              </Row>
              <Row label="轮到我时的提示音">
                <Switch checked={turnChime} disabled={!sound} onChange={setTurnChime} />
              </Row>
              <Row label="背景氛围">
                <Switch checked={ambience} disabled={!sound} onChange={setAmbienceEnabled} />
              </Row>
            </section>
          </div>

          <div className="prefs__col">
            <section className="prefs__group">
              <h3>通知</h3>
              <Row label="标签页提醒" title="切到别的标签页时，轮到你或有人邀请你，标签页标题会闪，浏览器允许时还会弹系统通知">
                <Switch checked={tabAlert} onChange={setTabAlert} />
              </Row>
              <Row label="好友上线提醒" title="切到别的标签页时，好友上线会让标签页标题闪">
                <Switch checked={tabAlert && friendOnline} disabled={!tabAlert} onChange={setFriendOnlineAlert} />
              </Row>
            </section>

            <section className="prefs__group">
              <h3>隐私</h3>
              <Row label="允许好友观战我的匹配对局">
                <Switch
                  checked={privacy?.friendsMaySpectate ?? true}
                  disabled={!privacy || saving}
                  onChange={(on) => void changePrivacy({ friendsMaySpectate: on })}
                />
              </Row>
              <div className="prefs__row">
                <span>谁能邀请我</span>
                <span className={!privacy || saving ? "prefs__off" : undefined}>
                  <Seg<Privacy["invitesFrom"]>
                    label="谁能邀请我"
                    value={privacy?.invitesFrom ?? "all"}
                    options={[
                      ["all", "所有人"],
                      ["friends", "只有好友"],
                    ]}
                    onChange={(v) => void changePrivacy({ invitesFrom: v })}
                  />
                </span>
              </div>
              <Row label="在线名单里显示我">
                <Switch
                  checked={privacy?.showInOnlineList ?? true}
                  disabled={!privacy || saving}
                  onChange={(on) => void changePrivacy({ showInOnlineList: on })}
                />
              </Row>
              {privacyFailed && !privacy && <p className="prefs__note muted">隐私设置没有读到，请稍后再试。</p>}
            </section>

            <section className="prefs__group prefs__group--account">
              <h3>账号</h3>
              {naming == null ? (
                <div className="prefs__row">
                  <span>昵称</span>
                  <span className="prefs__value">
                    <b>{shownName}</b>
                    <button
                      className="btn btn--ghost btn--small"
                      onClick={() => {
                        setNaming(shownName);
                        setNameError("");
                      }}
                    >
                      修改
                    </button>
                  </span>
                </div>
              ) : (
                <form
                  className="prefs__name"
                  onSubmit={(e) => {
                    e.preventDefault();
                    void saveName();
                  }}
                >
                  <span>昵称</span>
                  <input
                    className="input"
                    aria-label="新昵称"
                    autoFocus
                    value={naming}
                    onChange={(e) => {
                      setNaming(e.target.value);
                      setNameError("");
                    }}
                  />
                  <span className={`prefs__count${length > NAME_MAX ? " is-over" : ""}`}>
                    {length}/{NAME_MAX}
                  </span>
                  <button className="btn btn--primary btn--small" disabled={savingName || length < 1 || length > NAME_MAX || naming.trim() === shownName}>
                    保存
                  </button>
                  <button type="button" className="btn btn--ghost btn--small" onClick={() => setNaming(null)}>
                    取消
                  </button>
                  {nameError && <p className="prefs__name-error">{nameError}</p>}
                </form>
              )}
              {!sameName(shownName, handle) && (
                <div className="prefs__row">
                  <span>登录名</span>
                  <span className="prefs__value muted">{handle}</span>
                </div>
              )}
              <div className="prefs__row">
                <span>头像卡图</span>
                <span className="prefs__value">
                  <Avatar cardNo={avatar} name={handle} size={40} />
                  <button className="btn btn--ghost btn--small" aria-expanded={picking} onClick={() => setPicking(!picking)}>
                    {picking ? "收起" : "更换"}
                  </button>
                </span>
              </div>
              {picking && <AvatarPicker current={avatar} name={handle} onPick={(c) => void choose(c)} />}
              <div className="prefs__row">
                <span>密码</span>
                {!password && (
                  <button className="btn btn--ghost btn--small" onClick={() => setPassword(true)}>
                    修改密码
                  </button>
                )}
              </div>
              {password && <PasswordForm onCancel={() => setPassword(false)} onDone={() => setPassword(false)} />}
              <button className="btn btn--ghost prefs__out" onClick={() => void client.signOut()}>
                退出登录
              </button>
            </section>
          </div>
        </div>
      </div>
    </div>
  );
}
