import { useEffect, useRef, useState } from "react";
import { useDialogFocus } from "./useDialogFocus";
import { client } from "../net/client";
import { forgetPageError, REPORT_LIMIT, reportId, withPageError } from "../game/pageError";
import { useShortcutLayer } from "./table/shortcuts";

const PASSWORD_ERRORS: Record<string, string> = {
  WrongKey: "原密码不对。",
  WeakKey: "新密码太短了。",
  Offline: "没有连上服务器，请稍后再试。",
};

/** Changes the account's password. The account's other devices are signed out; this one stays signed in. */
export function PasswordForm({ onCancel, onDone }: { onCancel: () => void; onDone: () => void }) {
  const [old, setOld] = useState("");
  const [next, setNext] = useState("");
  const [again, setAgain] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const mismatch = again.length > 0 && again !== next;
  // The server would take it, and sign the other devices out for nothing.
  const same = next.length > 0 && next === old;
  const hint = same ? "新密码和原密码一样。" : mismatch ? "两次输入的新密码不一样。" : error;
  const form = useRef<HTMLFormElement>(null);
  // At the foot of the settings the hint and the buttons under it would be cut off.
  useEffect(() => {
    form.current?.scrollIntoView({ block: "nearest" });
  }, [hint]);
  const submit = async () => {
    setBusy(true);
    setError("");
    const status = await client.changePassword(old, next);
    setBusy(false);
    if (status === "Verified") {
      client.toast("密码改好了，其他设备需要用新密码重新登录。", "info");
      onDone();
    } else setError(PASSWORD_ERRORS[status] ?? `没有改成（${status}）。`);
  };
  return (
    <form
      ref={form}
      className="account__form"
      onSubmit={(e) => {
        e.preventDefault();
        if (!busy && old && next && next === again && !same) void submit();
      }}
    >
      <input type="password" aria-label="原密码" placeholder="原密码" autoComplete="current-password" value={old} onChange={(e) => setOld(e.target.value)} />
      <input type="password" aria-label="新密码" placeholder="新密码" autoComplete="new-password" value={next} onChange={(e) => setNext(e.target.value)} />
      <input type="password" aria-label="再输一次新密码" placeholder="再输一次新密码" autoComplete="new-password" value={again} onChange={(e) => setAgain(e.target.value)} />
      {hint && <p className="warn small">{hint}</p>}
      <div className="guide__actions">
        <button type="button" className="btn btn--ghost btn--small" onClick={onCancel}>
          取消
        </button>
        <button className="btn btn--primary btn--small" disabled={busy || !old || !next || next !== again || same}>
          {busy ? "正在修改…" : "修改密码"}
        </button>
      </div>
    </form>
  );
}

/**
 * Tells the admins about a problem, in a game or from the lobby. In a game the server keeps it with this player's
 * prompt at that moment, so the note only needs to say what went wrong; the last page error goes along.
 */
export function ReportPanel({ onClose, lobby = false }: { onClose: () => void; lobby?: boolean }) {
  useShortcutLayer(true, onClose);
  const [sent] = useState(() => new Map<string, string>());
  const [text, setText] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const said = text.trim();
  const length = [...said].length;
  const whole = withPageError(said);
  const panel = useRef<HTMLDivElement>(null);
  useDialogFocus(panel);
  // Closed before the answer comes, this window has nothing left to close: another may stand in its place by then.
  const open = useRef(true);
  useEffect(() => {
    open.current = true;
    return () => void (open.current = false);
  }, []);
  const send = async () => {
    setBusy(true);
    setError("");
    const receipt = await client.reportIssue(reportId(sent, whole), whole);
    setBusy(false);
    if (receipt?.accepted) {
      if (whole !== said) forgetPageError();
      client.toast("已发给管理员，谢谢。", "info");
      if (open.current) onClose();
    } else if (open.current) setError(receipt?.message || "没有发出去，请稍后再试。");
    else client.toast(`反馈没有发出去${receipt?.message ? `：${receipt.message}` : "，请稍后再试。"}`);
  };
  return (
    <div ref={panel} className="settings" role="dialog" aria-label="反馈问题" onClick={(e) => e.stopPropagation()}>
      <h3>反馈问题</h3>
      <textarea
        className="report__text"
        aria-label="哪里不对"
        placeholder={lobby ? "哪里不对，或者想要什么？" : "哪里不对？比如哪张牌的效果、哪一步的结果和预期不一样"}
        rows={5}
        value={text}
        readOnly={busy}
        autoFocus
        onChange={(e) => setText(e.target.value)}
      />
      {error && <p className="warn small">{error}</p>}
      {whole !== said && <p className="muted small">页面出错的记录会一起发送。</p>}
      <div className="guide__actions">
        <span className={length > REPORT_LIMIT ? "warn small" : "muted small"}>
          {length}/{REPORT_LIMIT}
        </span>
        <button className="btn btn--ghost btn--small" onClick={onClose}>
          {busy ? "关闭" : "取消"}
        </button>
        <button className="btn btn--primary btn--small" disabled={busy || length === 0 || length > REPORT_LIMIT} onClick={() => void send()}>
          {busy ? "正在发送…" : "发送"}
        </button>
      </div>
    </div>
  );
}
