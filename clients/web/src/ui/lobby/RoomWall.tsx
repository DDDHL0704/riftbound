import { useEffect, useState } from "react";
import { Avatar, MODE_NAME, tierClass } from "../Profile";
import { Name, useDisplayName } from "../Name";
import { Seg } from "../Pickers";
import type { RoomRow } from "../../game/types";
import { bestOfText, kindQuery, roomKind, sortRooms, useRoomList, waited, watchableRoom, type HallPlayer, type HallRoom, type RoomKind } from "./hall";
import { LockIcon } from "./RoomLock";

/*
 * The room list: every room players opened, waiting or full, as a wall of room cards. An open room shows its host, the
 * terms it was opened with and a join button; a full one shows both players and how far they are. A filter shows only
 * when it would change what is listed; a filtered list is read from the server a page at a time (#1266). Hosts'
 * legends are never shown, so nobody picks a deck against them before sitting down.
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
  complete,
  more,
  toRooms,
  active,
  canJoin,
  onJoin,
  onWatch,
  failed,
  retry,
  onRetry,
  lead,
}: {
  /** The lobby's read of every room players opened, first page on. */
  rooms: HallRoom[];
  /** That read holds every room, so its counts are whole. */
  complete: boolean;
  /** Reads the next page of every room, while there is one. */
  more: (() => void) | null;
  toRooms: (rows: RoomRow[]) => HallRoom[];
  /** The list is in view: only then does a filtered list keep reading. */
  active: boolean;
  /** The player can take this seat now (a deck is ready when it needs one, no search runs). */
  canJoin: (room: HallRoom) => boolean;
  onJoin: (room: HallRoom) => void;
  /** Watches a match being played; offered where the room allows it. */
  onWatch: (room: HallRoom) => void;
  /** The last read of the rooms failed: the list says so instead of claiming nobody opened one. */
  failed: boolean;
  retry: number;
  onRetry: () => void;
  /** Joining is the lobby's main action now (someone waits and nothing calls the player back to a table). */
  lead: boolean;
}) {
  useMinute();
  const [kind, setKind] = useState<RoomKind | "all">("all");
  const [show, setShow] = useState<"all" | "open">("all");
  const kinds = [...new Set(rooms.map(roomKind))].sort((a, b) => KIND_ORDER.indexOf(a) - KIND_ORDER.indexOf(b));
  // A filter whose rooms all left stops narrowing the list.
  const k = kind !== "all" && kinds.includes(kind) ? kind : "all";
  const ofKind = k === "all" ? rooms : rooms.filter((r) => roomKind(r) === k);
  const mixed = ofKind.some((r) => r.state === "open") && ofKind.some((r) => r.state !== "open");
  const status = mixed ? show : "all";
  const filtered = k !== "all" || status !== "all";
  const own = useRoomList({ ...kindQuery(k, status), limit: 30 }, active && filtered, retry);
  const list = filtered ? toRooms(own.rows) : rooms;
  const shown = sortRooms(list);
  const first = shown.find((r) => r.state === "open" && !r.mine && !r.locked && canJoin(r));
  const count = (n: number) => (complete ? ` ${n}` : "");
  const loadFailed = filtered ? own.failed : failed;
  const next = filtered ? own.more : more;
  return (
    <div className="wall">
      {(kinds.length > 1 || mixed) && (
        <div className="wall__bar">
          {kinds.length > 1 && (
            <Seg
              label="模式"
              value={k}
              options={[["all", `全部${count(rooms.length)}`] as const, ...kinds.map((m) => [m, `${KIND_NAME[m]}${count(rooms.filter((r) => roomKind(r) === m).length)}`] as const)]}
              onChange={setKind}
            />
          )}
          {mixed && (
            <Seg
              label="显示"
              value={status}
              options={[
                ["all", "全部"],
                ["open", "能加入"],
              ]}
              onChange={setShow}
            />
          )}
        </div>
      )}
      {loadFailed && (
        <div className="wall__empty">
          <LoadFailed text="房间列表没有读到。" onRetry={onRetry} />
        </div>
      )}
      {shown.length ? (
        <>
          <ul className="wall__grid">
            {shown.map((r) => (
              <li key={r.id}>
                <RoomCard room={r} canJoin={canJoin(r)} onJoin={onJoin} onWatch={onWatch} lead={lead && r === first} />
              </li>
            ))}
          </ul>
          {next && (
            <button className="btn btn--ghost wall__more" onClick={next}>
              更多房间
            </button>
          )}
        </>
      ) : (
        !loadFailed && (!filtered || own.ready) && <div className="wall__empty">{rooms.length ? "没有符合条件的房间" : "现在没有房间"}</div>
      )}
    </div>
  );
}

// The filter lists kinds in the order of the lobby's cards, the draft after sealed.
const KIND_ORDER: RoomKind[] = ["sealed", "draft", "friend"];
const KIND_NAME: Record<RoomKind, string> = { friend: "好友", sealed: "现开", draft: "两人轮抽" };

/** What a room was opened with, its way to play first. A game being played shows only what the server says of it. */
function Terms({ room }: { room: HallRoom }) {
  return (
    <span className="rcard__terms">
      {room.locked && (
        <span className="rcard__lock">
          <LockIcon />
        </span>
      )}
      <span>{room.draft ? "两人轮抽" : (MODE_NAME[room.mode] ?? room.mode)}</span>
      {(room.packs ?? []).map((p) => (
        <span key={p.name} className="rcard__pack">
          {p.name} {p.count != null && <b>{p.count}</b>}
        </span>
      ))}
      {room.bestOf != null && <span>{bestOfText(room.bestOf)}</span>}
      {room.opening && <span>{room.opening}</span>}
      {room.spectators === false && <span>不可观战</span>}
    </span>
  );
}

/** How far a full room is: the games won, then the game on (turn and points), or that they are getting ready. */
function progress(room: HallRoom) {
  const g = room.game;
  return [
    g?.games && `局分 ${g.games.join(":")}`,
    room.phase === "preparing" && "准备中",
    room.phase === "betweenGames" && "局间",
    g?.turn != null && `第 ${g.turn} 回合`,
    g?.score && `比分 ${g.score.join(":")}`,
  ]
    .filter(Boolean)
    .join(" · ");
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

function RoomCard({
  room,
  canJoin,
  onJoin,
  onWatch,
  lead,
}: {
  room: HallRoom;
  canJoin: boolean;
  onJoin: (room: HallRoom) => void;
  onWatch: (room: HallRoom) => void;
  lead: boolean;
}) {
  if (room.state === "playing") {
    const line = progress(room);
    const watchable = watchableRoom(room);
    return (
      <article className="rcard rcard--playing">
        <header className="rcard__head">
          <Seat player={room.host} />
          <span className="rcard__vs">对</span>
          <Seat player={room.guest} end />
        </header>
        <Terms room={room} />
        {(line || room.mine || watchable) && (
          <footer className="rcard__foot">
            <span className="rcard__live">
              {room.phase === "playing" && <span className="live" aria-hidden />}
              {line}
            </span>
            {room.mine && (
              <button className="btn btn--small btn--primary" disabled={!canJoin} onClick={() => onJoin(room)}>
                返回
              </button>
            )}
            {watchable && (
              <button className="btn btn--small" onClick={() => onWatch(room)}>
                观战
              </button>
            )}
          </footer>
        )}
      </article>
    );
  }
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
        <button className={`btn btn--small${lead || room.mine ? " btn--primary" : ""}`} disabled={!canJoin} onClick={() => onJoin(room)}>
          {room.mine ? "返回" : "加入"}
        </button>
      </footer>
    </article>
  );
}

/** The one table the lobby offers at the top of the open tray: someone waits there now. */
export function WaitingRow({ room, lead, onJoin }: { room: HallRoom; lead: boolean; onJoin: (room: HallRoom) => void }) {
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
      <button className={`btn${lead ? " btn--primary" : ""} waitrow__go`} onClick={() => onJoin(room)}>
        加入
      </button>
    </div>
  );
}
