import { useEffect, useState } from "react";
import { Avatar, MODE_NAME, tierClass } from "../Profile";
import { Name, useDisplayName } from "../Name";
import { Seg } from "../Pickers";
import { bestOfText, sortRooms, waited, type HallPlayer, type HallRoom } from "./hall";

/*
 * The room list: every room players opened, waiting or being played, as a wall of room cards. An open room shows its host,
 * the terms it was opened with and a join button; a game shows both players and how far it is. A filter shows only
 * when it would change what is listed. Hosts' legends are never shown, so nobody picks a deck against them before
 * sitting down.
 */

/** Re-renders once a minute, for the waiting times. */
function useMinute() {
  const [, tick] = useState(0);
  useEffect(() => {
    const t = setInterval(() => tick((n) => n + 1), 60_000);
    return () => clearInterval(t);
  }, []);
}

/** A list the lobby could not read, and a button that reads it again. */
export function LoadFailed({ text, onRetry }: { text: string; onRetry: () => void }) {
  return (
    <span className="loadfail">
      <span className="warn">{text}</span>
      <button className="btn btn--small" onClick={onRetry}>
        重试
      </button>
    </span>
  );
}

export function RoomWall({
  rooms,
  canJoin,
  onJoin,
  failed,
  onRetry,
  lead,
}: {
  /** Every room players opened: the open ones of the public list and the games being played in them. */
  rooms: HallRoom[];
  /** The player can take this seat now (a deck is ready when it needs one, no search runs). */
  canJoin: (room: HallRoom) => boolean;
  onJoin: (id: string) => void;
  /** The last read of the public rooms failed: the list says so instead of claiming nobody opened one. */
  failed: boolean;
  onRetry: () => void;
  /** Joining is the lobby's main action now (someone waits and nothing calls the player back to a table). */
  lead: boolean;
}) {
  useMinute();
  const [mode, setMode] = useState("all");
  const [show, setShow] = useState<"all" | "open">("all");
  const modes = [...new Set(rooms.map((r) => r.mode))].sort((a, b) => modeRank(a) - modeRank(b));
  const byMode = modes.length > 1 && modes.includes(mode) ? rooms.filter((r) => r.mode === mode) : rooms;
  const someClosed = byMode.some((r) => r.state !== "open") && byMode.some((r) => r.state === "open");
  // A filter that went away (its rooms left) stops narrowing the list.
  const shown = sortRooms(byMode).filter((r) => !(someClosed && show === "open") || r.state === "open");
  const first = shown.find((r) => r.state === "open" && canJoin(r));
  return (
    <div className="wall">
      {(modes.length > 1 || someClosed) && (
        <div className="wall__bar">
          {modes.length > 1 && (
            <Seg
              label="模式"
              value={modes.includes(mode) ? mode : "all"}
              options={[["all", `全部 ${rooms.length}`] as const, ...modes.map((m) => [m, `${MODE_NAME[m] ?? m} ${rooms.filter((r) => r.mode === m).length}`] as const)]}
              onChange={setMode}
            />
          )}
          {someClosed && (
            <Seg
              label="显示"
              value={show}
              options={[
                ["all", "全部"],
                ["open", "能加入"],
              ]}
              onChange={setShow}
            />
          )}
        </div>
      )}
      {failed && (
        <div className="wall__empty">
          <LoadFailed text="房间列表没有读到。" onRetry={onRetry} />
        </div>
      )}
      {shown.length ? (
        <ul className="wall__grid">
          {shown.map((r) => (
            <li key={r.id}>
              <RoomCard room={r} canJoin={canJoin(r)} onJoin={onJoin} lead={lead && r === first} />
            </li>
          ))}
        </ul>
      ) : (
        !failed && <div className="wall__empty">{rooms.length ? "没有符合条件的房间" : "现在没有房间"}</div>
      )}
    </div>
  );
}

// The filter lists modes in the order of the lobby's cards; one the web does not know goes last.
const MODE_ORDER = ["sealed", "friend"];
const modeRank = (mode: string) => (MODE_ORDER.includes(mode) ? MODE_ORDER.indexOf(mode) : MODE_ORDER.length);

/** What a room was opened with, its way to play first. A game being played shows only what the server says of it. */
function Terms({ room }: { room: HallRoom }) {
  return (
    <span className="rcard__terms">
      <span>{room.draft ? "两人轮抽" : (MODE_NAME[room.mode] ?? room.mode)}</span>
      {(room.packs ?? []).map((p) => (
        <span key={p.name} className="rcard__pack">
          {p.name} <b>{p.count}</b>
        </span>
      ))}
      {!room.packs?.length && room.packTotal != null && <span>{room.packTotal} 包</span>}
      {room.bestOf != null ? <span>{bestOfText(room.bestOf)}</span> : room.game?.games && <span>{bestOfText(3)}</span>}
      {room.opening && <span>{room.opening}</span>}
    </span>
  );
}

function Seat({ player, end }: { player?: HallPlayer; end?: boolean }) {
  const name = useDisplayName(player?.handle);
  if (!player) return null;
  return (
    <span className={`rcard__seat${end ? " rcard__seat--end" : ""}`}>
      <Avatar cardNo={player.avatarCardNo} name={name} size={36} />
      <span className="rcard__host">
        <strong>
          <Name handle={player.handle} />
        </strong>
        {player.tier && (
          <span>
            <span className={tierClass(player.tier)}>{player.tier}</span> {player.rating}
          </span>
        )}
      </span>
    </span>
  );
}

function RoomCard({ room, canJoin, onJoin, lead }: { room: HallRoom; canJoin: boolean; onJoin: (id: string) => void; lead: boolean }) {
  if (room.state === "playing")
    return (
      <article className="rcard rcard--playing">
        <header className="rcard__head">
          <Seat player={room.host} />
          <span className="rcard__vs">对</span>
          <Seat player={room.guest} end />
        </header>
        <Terms room={room} />
        {room.game && (
          <footer className="rcard__foot">
            <span className="rcard__live">
              <span className="live" aria-hidden />
              {[room.game.games && `局分 ${room.game.games.join(":")}`, `第 ${room.game.turn} 回合`, `比分 ${room.game.score.join(":")}`].filter(Boolean).join(" · ")}
            </span>
          </footer>
        )}
      </article>
    );
  return (
    <article className="rcard rcard--open">
      <header className="rcard__head">
        <Seat player={room.host} />
        <span className="rcard__seats" aria-label="1 人，共 2 座">
          1<i>/2</i>
        </span>
      </header>
      <Terms room={room} />
      <footer className="rcard__foot">
        <span className="muted">{waited(room.openedAt)}</span>
        <button className={`btn btn--small${lead ? " btn--primary" : ""}`} disabled={!canJoin} onClick={() => onJoin(room.id)}>
          加入
        </button>
      </footer>
    </article>
  );
}

/** The one table the lobby offers at the top of the open tray: someone waits there now. */
export function WaitingRow({ room, lead, onJoin }: { room: HallRoom; lead: boolean; onJoin: (id: string) => void }) {
  useMinute();
  const name = useDisplayName(room.host.handle);
  return (
    <div className="waitrow">
      <Avatar cardNo={room.host.avatarCardNo} name={name} size={36} />
      <strong>
        <Name handle={room.host.handle} />
      </strong>
      <Terms room={room} />
      <span className="muted small">{waited(room.openedAt)}</span>
      <button className={`btn${lead ? " btn--primary" : ""} waitrow__go`} onClick={() => onJoin(room.id)}>
        加入
      </button>
    </div>
  );
}
