import { useEffect, useState } from "react";
import { loadPreviewSets, type PreviewSet } from "../../game/previewCards";
import type { TournamentSummary } from "../../game/types";
import { LobbyNotices } from "../Notices";
import { stage } from "../Tournament";

// The sixth set's release day, as the user set it for the lobby's countdown (12-20); local midnight.
const SIXTH_SET_RELEASE = new Date(2027, 0, 29);

/**
 * What is coming up: the previewed set and the days until it is out, the next small tournament to sign up for or
 * follow, and the server's announcements. Each line is there only when it has something to say.
 */
export function Activity({
  server,
  tournaments,
  onPreview,
  onTournament,
}: {
  server: string;
  tournaments: TournamentSummary[];
  onPreview: (setCode: string) => void;
  onTournament: (id: string) => void;
}) {
  const [preview, setPreview] = useState<PreviewSet | null>(null);
  useEffect(() => {
    let live = true;
    void loadPreviewSets().then((sets) => live && setPreview(sets.find((s) => s.number === 6) ?? null));
    return () => {
      live = false;
    };
  }, []);
  const days = Math.ceil((SIXTH_SET_RELEASE.getTime() - Date.now()) / 86_400_000);
  const next = tournaments.find((t) => t.status === "Registration") ?? tournaments.find((t) => t.status === "Running");
  const faces = preview ? Object.values(preview.cards).filter((c) => c.image).slice(0, 3) : [];
  return (
    <section className="activity">
      {preview && (
        <button className="activity__row activity__set" onClick={() => onPreview(preview.code)}>
          <span className="activity__faces" aria-hidden>
            {faces.map((c) => (
              <img key={c.image} src={c.image} alt="" loading="lazy" draggable={false} />
            ))}
          </span>
          <span className="activity__text">
            <strong>第六弹预览卡</strong>
            {days > 0 && (
              <span className="muted activity__when">
                <span>1 月 29 日上市</span>
                <span>
                  还有 <b>{days}</b> 天
                </span>
              </span>
            )}
          </span>
        </button>
      )}
      {next && (
        <button className="activity__row" onClick={() => onTournament(next.id)}>
          <span className="activity__text">
            <strong>{next.title}</strong>
            <span className="muted">
              {next.status === "Running" && <span className="live" aria-hidden />} {stage(next)}
            </span>
          </span>
        </button>
      )}
      <LobbyNotices server={server} />
    </section>
  );
}
