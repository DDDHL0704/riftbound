import { useRef, useState } from "react";
import { client, watchRefusal, type PasswordRefusal } from "../../net/client";
import { Seg, Switch } from "../Pickers";
import { useShortcutLayer } from "../table/shortcuts";
import { useDialogFocus } from "../useDialogFocus";

/*
 * Room passwords (#1262): a room is open to all or to whoever has its password. A password lives in the field it was
 * typed in and in the one call that sends it; it is never stored, put in an address or written to a log.
 */

/** 4–32 characters, case kept as typed, not only spaces (the server counts Unicode code points and trims nothing). */
export function passwordOk(password: string) {
  const length = [...password].length;
  return length >= 4 && length <= 32 && password.trim().length > 0;
}

const REFUSED: Record<PasswordRefusal, string> = {
  ROOM_PASSWORD_REQUIRED: "",
  ROOM_PASSWORD_INVALID: "密码不对。",
  ROOM_PASSWORD_RATE_LIMITED: "密码错误次数过多，请稍后再试。",
};
export const refusalText = (code: PasswordRefusal) => REFUSED[code];

export function LockIcon() {
  return (
    <svg className="lock" viewBox="0 0 16 16" role="img" aria-label="需要密码">
      <title>需要密码</title>
      <path d="M5 7V5a3 3 0 0 1 6 0v2" fill="none" stroke="currentColor" strokeWidth="1.7" />
      <rect x="3" y="7" width="10" height="8" rx="1.8" fill="currentColor" />
    </svg>
  );
}

/** A new room's lock and whether it may be watched, beside the tray's other options. */
export function RoomLockPicker({
  locked,
  password,
  spectators,
  onLocked,
  onPassword,
  onSpectators,
}: {
  locked: boolean;
  password: string;
  spectators: boolean;
  onLocked: (locked: boolean) => void;
  onPassword: (password: string) => void;
  onSpectators: (on: boolean) => void;
}) {
  return (
    <>
      <Seg
        label="谁能加入"
        value={locked ? "password" : "public"}
        options={[
          ["public", "公开"],
          ["password", "密码"],
        ]}
        onChange={(v) => onLocked(v === "password")}
      />
      {locked && (
        <input
          className="input tray__password"
          type="password"
          autoComplete="off"
          aria-label="房间密码"
          placeholder="4–32 个字"
          aria-invalid={password !== "" && !passwordOk(password)}
          value={password}
          onChange={(e) => onPassword(e.target.value)}
        />
      )}
      <label className="tray__switch">
        <Switch checked={spectators} onChange={onSpectators} />
        允许观战
      </label>
    </>
  );
}

/** Asks for a locked room's password and joins with it; a wrong one is said here and the box stays. */
/** Asks a locked room's password to sit down, or with `watch` to watch the match (#1272). */
export function PasswordBox({ roomId, note, watch, onClose }: { roomId: string; note?: string; watch?: boolean; onClose: () => void }) {
  const [password, setPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(note ?? "");
  const box = useRef<HTMLFormElement>(null);
  useDialogFocus(box);
  useShortcutLayer(true, onClose);
  const join = async () => {
    setBusy(true);
    setError("");
    if (watch) {
      // Once the watch starts the lobby, and this box with it, gives way to the board.
      const code = await client.watchRoom(roomId, password);
      setBusy(false);
      if (code) {
        setError(code in REFUSED ? refusalText(code as PasswordRefusal) : watchRefusal(code));
        setPassword("");
      }
      return;
    }
    const refused = await client.joinRoom(roomId, password);
    setBusy(false);
    if (refused) {
      setError(refusalText(refused));
      setPassword("");
    } else if (client.state.phase !== "room") onClose();
  };
  return (
    <div className="pwbox" onClick={onClose}>
      <form
        ref={box}
        className="pwbox__card"
        role="dialog"
        aria-modal
        aria-label="房间密码"
        onClick={(e) => e.stopPropagation()}
        onSubmit={(e) => {
          e.preventDefault();
          void join();
        }}
      >
        <h3>
          <LockIcon />
          {roomId}
        </h3>
        <input
          className="input"
          type="password"
          autoComplete="off"
          aria-label="房间密码"
          placeholder="房间密码"
          autoFocus
          value={password}
          onChange={(e) => setPassword(e.target.value)}
        />
        {error && <p className="warn small">{error}</p>}
        <div className="guide__actions">
          <button type="button" className="btn btn--ghost btn--small" onClick={onClose}>
            取消
          </button>
          <button type="submit" className="btn btn--primary btn--small" disabled={busy || !password}>
            {watch ? "观战" : "加入"}
          </button>
        </div>
      </form>
    </div>
  );
}
