import { useEffect, useState } from "react";
import { Avatar, tierClass } from "../Profile";
import { Seg } from "../Pickers";
import { bestOfText, sortRooms, waited, type HallPulse, type HallRoom } from "./hall";

/*
 * The rooms of one way to play as a wall of room cards: host, seats, the terms a room was opened with, and a join
 * button. A filter shows only when it would change what is listed. Hosts' legends are never shown, so nobody picks a
 * deck against them before sitting down.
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
  rooms: HallRoom[];
  /** The player can take a seat now (a deck is ready, no search runs). */
  canJoin: boolean;
  onJoin: (id: string) => void;
  /** The last read of the public rooms failed: the wall says so instead of claiming nobody opened one. */
  failed: boolean;
  onRetry: () => void;
  /** Joining is the lobby's main action now (someone waits and nothing calls the player back to a table). */
  lead: boolean;
}) {
  useMinute();
  const [show, setShow] = useState<"all" | "open">("all");
  const [order, setOrder] = useState<"longest" | "newest">("longest");
  const [bestOf, setBestOf] = useState<0 | 1 | 3>(0);
  const someClosed = rooms.some((r) => r.state !== "open") && rooms.some((r) => r.state === "open");
  const bothFormats = rooms.some((r) => r.bestOf === 1) && rooms.some((r) => r.bestOf === 3);
  const timed = rooms.filter((r) => r.openedAt != null).length > 1;
  // A filter that went away (its rooms left) stops narrowing the list. Games being played, whose format is not
  // known, stay under any format.
  const shown = sortRooms(rooms, timed && order === "newest")
    .filter((r) => !(someClosed && show === "open") || r.state === "open")
    .filter((r) => !(bothFormats && bestOf) || r.bestOf == null || r.bestOf === bestOf);
  return (
    <div className="wall">
      {(someClosed || bothFormats || timed) && (
        <div className="wall__bar">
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
          {bothFormats && (
            <Seg<0 | 1 | 3>
              label="赛制"
              value={bestOf}
              options={[
                [0, "不限赛制"],
                [1, "单局"],
                [3, "三局两胜"],
              ]}
              onChange={setBestOf}
            />
          )}
          {timed && (
            <Seg
              label="排序"
              value={order}
              options={[
                ["longest", "等得最久"],
                ["newest", "最新"],
              ]}
              onChange={setOrder}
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
              <RoomCard room={r} canJoin={canJoin} onJoin={onJoin} lead={lead} />
            </li>
          ))}
        </ul>
      ) : (
        // The lobby leaves an empty wall out; this is what the filters left.
        rooms.length > 0 && <div className="wall__empty">没有符合条件的房间</div>
      )}
    </div>
  );
}

function RoomCard({ room, canJoin, onJoin, lead }: { room: HallRoom; canJoin: boolean; onJoin: (id: string) => void; lead: boolean }) {
  const playing = room.state === "playing";
  const seated = room.guest ? 2 : 1;
  return (
    <article className={`rcard rcard--${room.state}`}>
      <header className="rcard__head">
        <Avatar cardNo={room.host.avatarCardNo} name={room.host.handle} size={40} />
        <span className="rcard__host">
          <strong>{room.host.handle}</strong>
          {room.host.tier && (
            <span>
              <span className={tierClass(room.host.tier)}>{room.host.tier}</span> {room.host.rating}
            </span>
          )}
        </span>
        <span className={`rcard__seats${seated === 2 ? " is-full" : ""}`} aria-label={`${seated} 人，共 2 座`}>
          {seated}
          <i>/2</i>
        </span>
      </header>
      {room.state === "open" && (
        <div className="rcard__terms">
          {(room.packs ?? []).map((p) => (
            <span key={p.name} className="rcard__pack">
              {p.name} <b>{p.count}</b>
            </span>
          ))}
          {room.bestOf != null && <span>{bestOfText(room.bestOf)}</span>}
          {room.opening && <span>{room.opening}</span>}
        </div>
      )}
      <footer className="rcard__foot">
        {playing && room.game ? (
          <span className="rcard__live">
            <span className="live" aria-hidden />
            {[
              `对 ${room.guest?.handle}`,
              room.game.games && `局分 ${room.game.games.join(":")}`,
              `第 ${room.game.turn} 回合`,
              room.game.score.join(":"),
            ]
              .filter(Boolean)
              .join(" · ")}
          </span>
        ) : (
          <span className="muted">{waited(room.openedAt)}</span>
        )}
        {room.state === "open" && (
          <button className={`btn btn--small${lead ? " btn--primary" : ""}`} disabled={!canJoin} onClick={() => onJoin(room.id)}>
            加入
          </button>
        )}
      </footer>
    </article>
  );
}

const MODE_NAME: Record<string, string> = { sealed: "现开", friend: "好友房" };

/** A room someone waits in under another way to play, as one line above the open one's options. */
export function WaitingRow({ room, lead, onJoin }: { room: HallRoom; lead: boolean; onJoin: (id: string) => void }) {
  useMinute();
  return (
    <div className="waitrow">
      <Avatar cardNo={room.host.avatarCardNo} name={room.host.handle} size={36} />
      <strong>{room.host.handle}</strong>
      <span className="rcard__terms">
        <span>{MODE_NAME[room.mode] ?? room.mode}</span>
        {(room.packs ?? []).map((p) => (
          <span key={p.name} className="rcard__pack">
            {p.name} <b>{p.count}</b>
          </span>
        ))}
        {room.bestOf != null && <span>{bestOfText(room.bestOf)}</span>}
        {room.opening && <span>{room.opening}</span>}
      </span>
      <span className="muted small">{waited(room.openedAt)}</span>
      <button className={`btn${lead ? " btn--primary" : ""} waitrow__go`} onClick={() => onJoin(room.id)}>
        加入
      </button>
    </div>
  );
}

/**
 * Ranked and quick have no rooms: how many play and search there (the whole lobby's numbers on a server that does
 * not count them per mode), and the games being played when the server lists them.
 */
export function QueuePulse({ mode, pulse, games }: { mode: "ranked" | "quick"; pulse: HallPulse; games: HallRoom[] }) {
  const own = pulse.stats?.modes?.[mode];
  const playing = own?.playing ?? pulse.playing;
  const queued = own?.queued ?? pulse.queued;
  return (
    <div className="qpulse">
      <div className="qpulse__nums">
        {playing > 0 && (
          <span>
            <b>{playing}</b> 局进行中
          </span>
        )}
        {queued > 0 && (
          <span>
            <b>{queued}</b> 人在排队
          </span>
        )}
        {pulse.online != null && (
          <span>
            <b>{pulse.online}</b> 人在线
          </span>
        )}
      </div>
      {games.length > 0 && (
        <ul className="wall__grid">
          {games.map((g) => (
            <li key={g.id}>
              <RoomCard room={g} canJoin={false} onJoin={() => undefined} lead={false} />
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
