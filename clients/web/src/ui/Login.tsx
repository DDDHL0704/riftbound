import { useState, type CSSProperties } from "react";
import { client, picksServer, type ClientState } from "../net/client";
import { cardInfo, useCards } from "../game/cards";
import { LoginNews } from "./Notices";

// One of these illustrations fills the portal on each visit. `focus` is where the face sits on the print,
// so the crop keeps it in the arch.
const ARTS = [
  { cardNo: "OGN·299/298", focus: "54% 20%" },
  { cardNo: "UNL-234/219", focus: "47% 22%" },
];
const art = ARTS[Math.floor(Math.random() * ARTS.length)];

const MIN_PASSWORD = 6;

export function LoginScreen({ state }: { state: ClientState }) {
  useCards();
  const [register, setRegister] = useState(false);
  const [handle, setHandle] = useState(state.handle);
  const [password, setPassword] = useState("");
  const [confirm, setConfirm] = useState("");
  const [server, setServer] = useState(state.server);
  const [problem, setProblem] = useState("");
  const busy = state.phase === "connecting";
  const image = cardInfo(art.cardNo)?.image;
  const note = problem || state.connectionNote;

  const switchTo = (next: boolean) => {
    if (next) client.stopReturning();
    setRegister(next);
    setProblem("");
    setConfirm("");
  };
  const submit = () => {
    if (!handle.trim()) return setProblem("请填写玩家名。");
    if (register && password.length < MIN_PASSWORD) return setProblem(`密码至少 ${MIN_PASSWORD} 位。`);
    if (!password) return setProblem("请填写密码。");
    if (register && confirm !== password) return setProblem("两次输入的密码不一样。");
    setProblem("");
    void client.signIn(server.trim(), handle, password, register);
  };

  return (
    <main className="login">
      {image && <img className="login__glow" src={image} alt="" aria-hidden draggable={false} />}
      <div className="login__portal" aria-hidden>
        <div className="login__window">
          {image && <img src={image} alt="" draggable={false} style={{ "--focus": art.focus } as CSSProperties} />}
        </div>
      </div>
      {/* Typing here means signing in by hand. */}
      <section className="login__panel" onChange={() => client.stopReturning()}>
        <h1 className="gate__title login__title">符文战场</h1>
        <LoginNews server={state.server} />
        <div className="login__tabs" role="tablist" aria-label="账号">
          <button role="tab" aria-selected={!register} data-auth="signin" onClick={() => switchTo(false)}>
            登录
          </button>
          <button role="tab" aria-selected={register} data-auth="register" onClick={() => switchTo(true)}>
            注册
          </button>
        </div>
        <form
          className="login__form"
          onSubmit={(e) => {
            e.preventDefault();
            submit();
          }}
        >
          <input
            className="input"
            name="handle"
            value={handle}
            onChange={(e) => setHandle(e.target.value)}
            placeholder="玩家名"
            aria-label="玩家名"
            autoComplete="username"
            // An account from before new names were kept to 24 characters may have a longer one.
            maxLength={register ? 24 : undefined}
            autoFocus
            disabled={busy}
          />
          <input
            className="input"
            name="password"
            type="password"
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            placeholder={register ? `密码（至少 ${MIN_PASSWORD} 位）` : "密码"}
            aria-label="密码"
            autoComplete={register ? "new-password" : "current-password"}
            disabled={busy}
          />
          {register && (
            <input
              className="input login__confirm"
              name="confirm"
              type="password"
              value={confirm}
              onChange={(e) => setConfirm(e.target.value)}
              placeholder="再输一次密码"
              aria-label="再输一次密码"
              autoComplete="new-password"
              disabled={busy}
            />
          )}
          <button className="btn btn--primary btn--wide login__go" type="submit" disabled={busy}>
            {busy ? (register ? "正在注册…" : "正在登录…") : register ? "注册并进入" : "登录"}
          </button>
          <p className="login__note" role="status">
            {note}
          </p>
        </form>
        {picksServer() && (
          <details className="gate__advanced login__server">
            <summary>服务器地址</summary>
            <input className="input" value={server} onChange={(e) => setServer(e.target.value)} aria-label="服务器地址" disabled={busy} />
          </details>
        )}
      </section>
    </main>
  );
}
