import { Component, type ErrorInfo, type ReactNode } from "react";
import { rememberPageError } from "../game/pageError";
import { client } from "../net/client";

/**
 * Stands in for the whole page when drawing it failed, where React would leave a blank window. Loading it again comes
 * back to the room by itself; one that fails each time is left for the lobby, its match going on. What went wrong is
 * kept for a report.
 */
export class ErrorPage extends Component<{ children: ReactNode }, { failed: boolean }> {
  state = { failed: false };

  static getDerivedStateFromError() {
    return { failed: true };
  }

  componentDidCatch(error: unknown, info: ErrorInfo) {
    rememberPageError(error, info.componentStack);
  }

  render() {
    if (!this.state.failed) return this.props.children;
    return (
      <div className="pagefail" role="alert">
        <p>页面出错了，重新载入后会回到刚才的地方。</p>
        <div className="pagefail__actions">
          <button className="btn btn--primary" onClick={() => location.reload()}>
            重新载入
          </button>
          {client.hasResumableRoom() && (
            <button
              className="btn btn--ghost"
              onClick={() => {
                client.forgetRoom();
                location.reload();
              }}
            >
              返回大厅
            </button>
          )}
        </div>
      </div>
    );
  }
}
