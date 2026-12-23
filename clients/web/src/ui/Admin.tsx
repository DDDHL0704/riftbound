import { useCallback, useEffect, useState } from "react";
import { client } from "../net/client";
import { Seg } from "./Pickers";
import { noticeDate, type Notice } from "./Notices";
import type { PlayerMatch } from "../game/types";

// The admin hub (#1086): reads answer { success, value, errorCode }, writes { accepted, status }.
type Read<T> = { success: boolean; value?: T | null; errorCode?: string | null };
type Write = { accepted: boolean; status: string };
type Player = { handle: string; registeredAtUtc: string; online: boolean; banned: boolean; banReason?: string | null; inMatchRoomId?: string | null };
type Match = { roomId: string; mode: string; players: string[]; status: string; createdAtUtc: string; eventSequence: number };
/** Mirrors AdminBanDto (#1100): `untilUnixMs` is absent for a ban without an end. */
type Ban = { handle: string; banned: boolean; reason?: string | null; untilUnixMs?: number | null; bannedBy?: string | null };
type Stats = { activeMatches: number; maxActiveMatches: number; onlinePlayers: number };
type Report = {
  id: number;
  roomId: string;
  reporter: string;
  eventSequence: number;
  text: string;
  clientVersion: string;
  createdAtUtc: string;
  resolved: boolean;
  resolvedBy?: string | null;
  resolution?: string | null;
  prompt?: unknown;
};

type Tab = "players" | "matches" | "reports" | "notices";
const TABS = [
  ["players", "玩家"],
  ["matches", "对局"],
  ["reports", "反馈"],
  ["notices", "公告"],
] as const;
const PAGE = 30;

const STATUS: Record<string, string> = {
  UnknownHandle: "没有这个账号。",
  WeakKey: "新密码太短了。",
  PLAYER_IN_MATCH: "这名玩家正在对局，等这局结束再改名。",
  HandleClaimed: "这个名字已经有人用了。",
  InvalidHandle: "这个名字不能用。",
  MATCH_NOT_FOUND: "这局已经结束了。",
  NotFound: "找不到了，可能已经处理过。",
  INVALID_PAYLOAD: "请先写处理说明。",
  ADMIN_ONLY: "只有管理员可以这样做。",
};
const said = (w: Write | null) => (w ? (STATUS[w.status] ?? `没有成功（${w.status}）。`) : "没有连上服务器。");

// How long a new ban lasts, in days; 0 has no end.
const BAN_DAYS = [
  [0, "永久"],
  [1, "1 天"],
  [7, "7 天"],
  [30, "30 天"],
] as const;

const when = (iso: string) => new Date(iso).toLocaleString("zh-CN", { month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit" });
const MODES: Record<string, string> = { quick: "快速匹配", ranked: "排位", friend: "好友房", practice: "人机练习", sealed: "现开" };

/*
 * "管理" from the lobby bar, for accounts the server lists as admins: players (ban, unban, reset a password,
 * rename), unfinished matches (end one), and problem reports (read with the reporter's prompt, mark handled).
 * Each list opens its item beside it, as the deck pages do.
 */
export function AdminPage({ onClose }: { onClose: () => void }) {
  const [tab, setTab] = useState<Tab>("players");
  const [stats, setStats] = useState<Stats | null>(null);
  const loadStats = useCallback(async () => {
    const r = await client.admin<Read<Stats>>("AdminStats");
    if (r?.success && r.value) setStats(r.value);
  }, []);
  useEffect(() => {
    void loadStats();
  }, [loadStats, tab]);
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);

  return (
    <main className="library admin">
      <header className="library__bar">
        <h1 className="gallery__title">管理</h1>
        <Seg<Tab> label="分类" value={tab} options={TABS} onChange={setTab} />
        {stats && (
          <span className="muted small">
            进行中 {stats.activeMatches} 局{stats.maxActiveMatches > 0 ? `（上限 ${stats.maxActiveMatches}）` : ""}，在线 {stats.onlinePlayers} 人
          </span>
        )}
        <button className="btn btn--ghost library__back" onClick={onClose}>
          返回大厅
        </button>
      </header>
      {tab === "players" && <Players onChanged={loadStats} />}
      {tab === "matches" && <Matches onChanged={loadStats} />}
      {tab === "reports" && <Reports />}
      {tab === "notices" && <Notices />}
    </main>
  );
}

function useList<T>(load: () => Promise<Read<T[]> | null>) {
  const [items, setItems] = useState<T[] | null>(null);
  const [failed, setFailed] = useState(false);
  const reload = useCallback(async () => {
    const r = await load();
    setFailed(!r?.success);
    setItems(r?.success ? (r.value ?? []) : []);
  }, [load]);
  useEffect(() => {
    void reload();
  }, [reload]);
  return { items, failed, reload };
}

function Players({ onChanged }: { onChanged: () => void }) {
  const load = useCallback(() => client.admin<Read<Player[]>>("AdminListPlayers"), []);
  const { items, failed, reload } = useList(load);
  // The player list says who is banned; the ban list adds until when.
  const loadBans = useCallback(() => client.admin<Read<Ban[]>>("AdminListBans"), []);
  const bans = useList(loadBans);
  const [filter, setFilter] = useState("");
  const [focus, setFocus] = useState<string | null>(null);
  const shown = (items ?? []).filter((p) => !filter || p.handle.includes(filter.trim().toLowerCase()));
  const player = items?.find((p) => p.handle === focus) ?? null;
  return (
    <section className="library__body">
      <div className="admin__list">
        <input className="input admin__filter" placeholder="按名字找" aria-label="按名字找" value={filter} onChange={(e) => setFilter(e.target.value)} />
        {failed ? (
          <p className="muted">玩家列表没有取到。</p>
        ) : (
          <ul className="admin__rows" role="listbox" aria-label="玩家">
            {shown.map((p) => (
              <li key={p.handle}>
                <button role="option" aria-selected={p.handle === focus} className={p.handle === focus ? "is-on" : ""} onClick={() => setFocus(p.handle)}>
                  <strong>{p.handle}</strong>
                  <span className={p.banned ? "warn" : p.inMatchRoomId ? "" : "muted"}>{p.banned ? "已封禁" : p.inMatchRoomId ? "对局中" : p.online ? "在线" : "离线"}</span>
                  <span className="muted">{when(p.registeredAtUtc)}注册</span>
                </button>
              </li>
            ))}
          </ul>
        )}
      </div>
      {player && (
        <PlayerSide
          key={player.handle}
          player={player}
          ban={bans.items?.find((b) => b.handle === player.handle)}
          onChanged={async (handle) => {
            await Promise.all([reload(), bans.reload()]);
            if (handle) setFocus(handle);
            onChanged();
          }}
        />
      )}
    </section>
  );
}

/** One field and one button: a reason to ban, a new password, a new name. A password counts as typed, spaces and all. */
function Action({ label, placeholder, type = "text", danger, run }: { label: string; placeholder: string; type?: string; danger?: boolean; run: (value: string) => Promise<void> }) {
  const [value, setValue] = useState("");
  const [busy, setBusy] = useState(false);
  const text = type === "password" ? value : value.trim();
  return (
    <form
      className="admin__action"
      onSubmit={async (e) => {
        e.preventDefault();
        if (busy || !text) return;
        setBusy(true);
        await run(text);
        setBusy(false);
        setValue("");
      }}
    >
      <input className="input" type={type} placeholder={placeholder} aria-label={placeholder} autoComplete="off" value={value} onChange={(e) => setValue(e.target.value)} />
      <button className={`btn btn--small ${danger ? "btn--danger" : "btn--ghost"}`} disabled={busy || !text}>
        {label}
      </button>
    </form>
  );
}

function PlayerSide({ player, ban, onChanged }: { player: Player; ban?: Ban; onChanged: (handle?: string) => Promise<void> }) {
  const [note, setNote] = useState("");
  const [days, setDays] = useState<number>(0);
  const done = async (w: Write | null, ok: string, handle?: string) => {
    setNote(w?.accepted ? ok : said(w));
    if (w?.accepted) await onChanged(handle);
  };
  return (
    <div className="library__side admin__side">
      <div>
        <h2>{player.handle}</h2>
        <p className="muted small">
          {when(player.registeredAtUtc)}注册，{player.inMatchRoomId ? `正在 ${player.inMatchRoomId} 对局` : player.online ? "在线" : "离线"}
        </p>
        {player.banned && (
          <p className="warn small">
            {ban?.untilUnixMs ? `封禁到 ${when(new Date(ban.untilUnixMs).toISOString())}` : "已封禁"}
            {player.banReason ? `：${player.banReason}` : ""}
          </p>
        )}
      </div>
      {player.banned ? (
        <button className="btn btn--ghost btn--small" onClick={async () => done(await client.admin<Write>("AdminUnban", player.handle), "已解封。")}>
          解封
        </button>
      ) : (
        <div className="admin__ban">
          <Seg<number> label="封禁时长" value={days} options={BAN_DAYS} onChange={setDays} />
          <Action
            label="封号"
            placeholder="封号原因，玩家登录时会看到"
            danger
            run={async (reason) =>
              done(
                await client.admin<Write>("AdminBanPlayer", player.handle, reason, days ? Date.now() + days * 86_400_000 : null),
                days ? `已封号 ${days} 天，玩家已被请出。` : "已封号，玩家已被请出。",
              )
            }
          />
        </div>
      )}
      <Action label="重置密码" placeholder="新密码" type="password" run={async (password) => done(await client.adminResetPassword(player.handle, password), "密码已重置，把新密码告诉玩家。")} />
      <Action
        label="改名"
        placeholder="新名字"
        run={async (name) => {
          const next = name.toLowerCase();
          await done(await client.admin<Write>("AdminRename", player.handle, next), `已改名为 ${next}，原密码照用。`, next);
        }}
      />
      {note && <p className="small">{note}</p>}
      <RankedRecords handle={player.handle} />
    </div>
  );
}

/**
 * The player's recent ranked games, any of which can be voided (#1100): the result comes off both records and the
 * ladder takes back the rating it gave. A voided game stays in the list, marked.
 */
function RankedRecords({ handle }: { handle: string }) {
  const [games, setGames] = useState<PlayerMatch[] | null>(null);
  const [voiding, setVoiding] = useState<string | null>(null);
  const [note, setNote] = useState("");
  const load = useCallback(async () => {
    const r = await fetch(`${client.getState().server.replace(/\/$/, "")}/players/${encodeURIComponent(handle)}/matches?limit=20`).catch(() => null);
    const all = r?.ok ? ((await r.json()) as PlayerMatch[]) : [];
    setGames(all.filter((m) => m.mode === "ranked"));
  }, [handle]);
  useEffect(() => {
    void load();
  }, [load]);
  if (!games?.length) return null;
  return (
    <div className="admin__games">
      <h3>排位战绩</h3>
      <ul className="admin__rows" aria-label="排位战绩">
        {games.map((m) => (
          <li key={m.roomId}>
            <button
              className={m.roomId === voiding ? "is-on" : ""}
              aria-pressed={m.roomId === voiding}
              disabled={m.voided}
              onClick={() => (setVoiding(m.roomId === voiding ? null : m.roomId), setNote(""))}
            >
              <strong>
                {m.won ? "胜" : "负"} {m.opponent ?? "—"}
              </strong>
              <span className="muted">{m.voided ? "已作废" : m.ratingDelta != null ? (m.ratingDelta > 0 ? `+${m.ratingDelta}` : m.ratingDelta) : ""}</span>
              <span className="muted">{when(m.finishedAtUtc)}</span>
            </button>
            {m.roomId === voiding && (
              <Action
                label="作废这局"
                placeholder="作废原因"
                danger
                run={async (reason) => {
                  const r = await client.admin<Read<unknown>>("AdminVoidMatch", m.roomId, reason);
                  if (r?.success) {
                    setVoiding(null);
                    setNote(`已作废 ${m.roomId}，双方战绩和积分已退回。`);
                    await load();
                  } else setNote(r ? (r.errorCode === "MATCH_NOT_FOUND" ? "找不到这局，可能已经作废过。" : `没有成功（${r.errorCode ?? "未知原因"}）。`) : "没有连上服务器。");
                }}
              />
            )}
          </li>
        ))}
      </ul>
      {note && <p className="small">{note}</p>}
    </div>
  );
}

function Matches({ onChanged }: { onChanged: () => void }) {
  const load = useCallback(() => client.admin<Read<Match[]>>("AdminListMatches"), []);
  const { items, failed, reload } = useList(load);
  const [focus, setFocus] = useState<string | null>(null);
  const [arming, setArming] = useState(false);
  const [note, setNote] = useState("");
  const match = items?.find((m) => m.roomId === focus) ?? null;
  return (
    <section className="library__body">
      <div className="admin__list">
        {failed ? (
          <p className="muted">对局列表没有取到。</p>
        ) : items && !items.length ? (
          <p className="muted">现在没有未结束的对局。</p>
        ) : (
          <ul className="admin__rows" role="listbox" aria-label="未结束的对局">
            {(items ?? []).map((m) => (
              <li key={m.roomId}>
                <button
                  role="option"
                  aria-selected={m.roomId === focus}
                  className={m.roomId === focus ? "is-on" : ""}
                  onClick={() => {
                    setFocus(m.roomId);
                    setArming(false);
                    setNote("");
                  }}
                >
                  <strong>{m.players.join(" 对 ") || "等人中"}</strong>
                  <span className="muted">{MODES[m.mode] ?? m.mode}</span>
                  <span className="muted">{when(m.createdAtUtc)}</span>
                </button>
              </li>
            ))}
          </ul>
        )}
      </div>
      {match && (
        <div className="library__side admin__side">
          <div>
            <h2>{match.players.join(" 对 ") || "等人中"}</h2>
            <p className="muted small">
              {MODES[match.mode] ?? match.mode}，房间 {match.roomId}，{when(match.createdAtUtc)}开局，已到第 {match.eventSequence} 步
            </p>
          </div>
          <button
            className={`btn btn--small ${arming ? "btn--danger" : "btn--ghost"}`}
            onBlur={() => setArming(false)}
            onClick={async () => {
              if (!arming) return setArming(true);
              const w = await client.admin<Write>("AdminEndMatch", match.roomId);
              setArming(false);
              if (w?.accepted) {
                setFocus(null);
                await reload();
                onChanged();
              } else setNote(said(w));
            }}
          >
            {arming ? "再按一次结束，不记战绩" : "结束这局"}
          </button>
          {note && <p className="small">{note}</p>}
        </div>
      )}
    </section>
  );
}

function Reports() {
  const [open, setOpen] = useState(true);
  const [page, setPage] = useState(0);
  const load = useCallback(() => client.admin<Read<Report[]>>("AdminListReportsPage", open, page, PAGE), [open, page]);
  const { items, failed, reload } = useList(load);
  const [focus, setFocus] = useState<number | null>(null);
  const [detail, setDetail] = useState<Report | null>(null);
  const [note, setNote] = useState("");
  useEffect(() => {
    setDetail(null);
    setNote("");
    if (focus === null) return;
    let live = true;
    void client.admin<Read<Report>>("AdminGetReport", focus).then((r) => {
      if (live && r?.success && r.value) setDetail(r.value);
    });
    return () => {
      live = false;
    };
  }, [focus]);
  return (
    <section className="library__body">
      <div className="admin__list">
        <Seg<"open" | "all">
          label="范围"
          value={open ? "open" : "all"}
          options={[
            ["open", "未处理"],
            ["all", "全部"],
          ]}
          onChange={(v) => {
            setOpen(v === "open");
            setPage(0);
            setFocus(null);
          }}
        />
        {failed ? (
          <p className="muted">反馈没有取到。</p>
        ) : items && !items.length ? (
          <p className="muted">{page > 0 ? "没有更多了。" : open ? "没有未处理的反馈。" : "还没有人反馈问题。"}</p>
        ) : (
          <ul className="admin__rows" role="listbox" aria-label="反馈">
            {(items ?? []).map((r) => (
              <li key={r.id}>
                <button role="option" aria-selected={r.id === focus} className={`admin__report${r.id === focus ? " is-on" : ""}`} onClick={() => setFocus(r.id)}>
                  <strong>{r.reporter}</strong>
                  <span className={r.resolved ? "muted" : ""}>{r.resolved ? "已处理" : "未处理"}</span>
                  <span className="muted">{when(r.createdAtUtc)}</span>
                  <span className="admin__text">{r.text}</span>
                </button>
              </li>
            ))}
          </ul>
        )}
        {(page > 0 || (items?.length ?? 0) === PAGE) && (
          <div className="library__actions">
            <button className="btn btn--ghost btn--small" disabled={page === 0} onClick={() => setPage(page - 1)}>
              上一页
            </button>
            <button className="btn btn--ghost btn--small" disabled={(items?.length ?? 0) < PAGE} onClick={() => setPage(page + 1)}>
              下一页
            </button>
          </div>
        )}
      </div>
      {detail && (
        <div className="library__side admin__side">
          <div>
            <h2>{detail.reporter} 的反馈</h2>
            <p className="muted small">
              {detail.roomId ? `房间 ${detail.roomId}，第 ${detail.eventSequence} 步` : "大厅"}，{when(detail.createdAtUtc)}，网页版本 {detail.clientVersion || "未知"}
            </p>
          </div>
          <p className="admin__said">{detail.text}</p>
          {detail.prompt != null && (
            <details className="admin__prompt">
              <summary>当时的行动提示</summary>
              <pre>{JSON.stringify(detail.prompt, null, 2)}</pre>
            </details>
          )}
          {detail.resolved ? (
            <p className="muted small">
              {detail.resolvedBy ?? "管理员"}已处理：{detail.resolution}
            </p>
          ) : (
            <Action
              label="标为已处理"
              placeholder="处理说明"
              run={async (resolution) => {
                const w = await client.admin<Write>("AdminResolveReport", detail.id, resolution);
                if (!w?.accepted) return setNote(said(w));
                setNote("");
                await reload();
                const r = await client.admin<Read<Report>>("AdminGetReport", detail.id);
                if (r?.success && r.value) setDetail(r.value);
              }}
            />
          )}
          {note && <p className="small">{note}</p>}
        </div>
      )}
    </section>
  );
}

// How long a new announcement shows; 0 keeps it until deleted.
const LASTS = [
  [1, "1 天"],
  [3, "3 天"],
  [7, "7 天"],
  [0, "一直"],
] as const;
const NOTICE_MAX = 300;
const DAY = 86_400_000;

/** Announcements shown over the lobby and on the sign-in page (#1098): write one, see them all, delete one. */
function Notices() {
  const load = useCallback(() => client.admin<Read<Notice[]>>("AdminListAnnouncements"), []);
  const { items, failed, reload } = useList(load);
  const [text, setText] = useState("");
  const [days, setDays] = useState<0 | 1 | 3 | 7>(3);
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState("");
  const [arming, setArming] = useState<number | null>(null);
  // One id per announcement being written, so a retry after a lost answer does not post it twice.
  const [postId, setPostId] = useState(newId);
  const length = [...text.trim()].length;
  const now = Date.now();
  const post = async () => {
    if (busy || !length || length > NOTICE_MAX) return;
    setBusy(true);
    const r = await client.admin<Read<Notice>>("AdminPostAnnouncement", postId, text.trim(), days ? Date.now() + days * DAY : null);
    setBusy(false);
    if (!r?.success) return setNote(!r ? "没有连上服务器。" : r.errorCode === "INVALID_PAYLOAD" ? "公告要写内容，最多 300 字。" : (STATUS[r.errorCode ?? ""] ?? `没有成功（${r.errorCode}）。`));
    setNote("");
    setText("");
    setPostId(newId());
    await reload();
  };
  return (
    <section className="library__body">
      <div className="admin__list">
        <form
          className="admin__notice"
          onSubmit={(e) => {
            e.preventDefault();
            void post();
          }}
        >
          <textarea
            className="report__text"
            aria-label="公告内容"
            placeholder="大厅和登录页都会显示"
            rows={3}
            value={text}
            onChange={(e) => setText(e.target.value)}
          />
          <div className="admin__noticebar">
            <Seg<0 | 1 | 3 | 7> label="显示多久" value={days} options={LASTS} onChange={setDays} />
            {length > NOTICE_MAX - 50 && <span className={length > NOTICE_MAX ? "warn small" : "muted small"}>{length} / {NOTICE_MAX}</span>}
            <button className="btn btn--primary btn--small" disabled={busy || !length || length > NOTICE_MAX}>
              发布
            </button>
          </div>
          {note && <p className="admin__said">{note}</p>}
        </form>
        {failed ? (
          <p className="muted">公告没有取到。</p>
        ) : (
          <ul className="admin__notices" aria-label="公告">
            {(items ?? []).map((n) => {
              const over = n.expiresAtUtc != null && n.expiresAtUtc <= now;
              return (
                <li key={n.id} className={over ? "is-over" : ""}>
                  <p>{n.text}</p>
                  <span className="muted small">
                    {noticeDate(n.createdAtUtc)}发布，{n.expiresAtUtc == null ? "一直显示" : over ? "已过期" : `${noticeDate(n.expiresAtUtc)}到期`}
                  </span>
                  <button
                    className={`btn btn--small ${arming === n.id ? "btn--danger" : "btn--ghost"}`}
                    onBlur={() => setArming(null)}
                    onClick={async () => {
                      if (arming !== n.id) return setArming(n.id);
                      setArming(null);
                      const r = await client.admin<Read<null>>("AdminDeleteAnnouncement", n.id);
                      if (r?.success) await reload();
                      else setNote(r ? `没有删掉（${r.errorCode}）。` : "没有连上服务器。");
                    }}
                  >
                    {arming === n.id ? "再按一次删除" : "删除"}
                  </button>
                </li>
              );
            })}
          </ul>
        )}
      </div>
    </section>
  );
}

// randomUUID needs a secure page, and the play server is plain http.
const newId = () => Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) => b.toString(16).padStart(2, "0")).join("");
