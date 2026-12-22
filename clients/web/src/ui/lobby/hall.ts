import { useEffect, useState } from "react";
import { client, type OnlinePlayer } from "../../net/client";
import { openingTag } from "../../game/opening";
import { draftSetsText } from "../../game/draft";
import { OFFICIAL_PACKS } from "../../game/sealed";
import type { LobbyStats, RoomQuery, RoomRow, SealedSet, TournamentSummary } from "../../game/types";

/*
 * The rooms players opened, as the lobby's room wall shows them, and the live numbers on the mode cards. The server
 * lists every room players opened, waiting or full (#1266); the queues, tournaments and practice are nobody's room
 * and never listed. Per-mode numbers come from /lobby/stats.
 */

export type HallPlayer = { handle: string; avatarCardNo?: string | null; tier?: string; rating?: number };

export type HallRoom = {
  id: string;
  mode: string;
  /** open: a seat is free; playing: both seated. */
  state: "open" | "playing";
  /** How far a full room is: choosing cards or getting ready, a game on, or between games. */
  phase?: "preparing" | "playing" | "betweenGames";
  host: HallPlayer;
  guest?: HallPlayer;
  bestOf?: number;
  /** The opening when it is not the standard one (城市赛 · 后手多抽). */
  opening?: string;
  /** A sealed room's packs, by set name. */
  packs?: { name: string; count?: number }[];
  /** A two-player draft (unofficial): a sealed room whose two players pick from packs they pass to each other. */
  draft?: boolean;
  openedAt?: number;
  /** The game on: its turn and points; `games` won each in a best of three. */
  game?: { turn?: number; score?: [number, number]; games?: [number, number] };
  /** Sitting down takes a password (#1262); `askPassword` when this account would have to give it. */
  locked?: boolean;
  askPassword?: boolean;
  /** The server lets this account take the free seat (not full, not kept for someone else). */
  canJoin: boolean;
  /** This account has a seat here: the room is theirs to go back to. */
  mine?: boolean;
  /** Others may watch (#1258): the room says so when they may not. */
  spectators?: boolean;
  /** This account may watch the match now (#1275); `watchPassword` when it has to give the room's password. */
  watchable?: boolean;
  watchPassword?: boolean;
};

/** Everyone online, games being played and players searching, with the server's per-mode numbers when it sends them. */
export type HallPulse = { online?: number; playing: number; queued: number; stats: LobbyStats | null };

const time = (iso?: string | null) => {
  const t = iso ? Date.parse(iso) : NaN;
  return Number.isNaN(t) ? undefined : t;
};

const playerFrom = (online: OnlinePlayer[] | null) => (handle: string): HallPlayer => {
  const p = online?.find((o) => o.handle === handle);
  return { handle, avatarCardNo: p?.avatarCardNo, tier: p?.tier, rating: p?.rating };
};

/** The rooms the server lists, players in seat order, with each one's picture and tier when they are online. */
export function hallRooms(list: RoomRow[], online: OnlinePlayer[] | null, sets: SealedSet[], me: string): HallRoom[] {
  const who = playerFrom(online);
  const setName = (code?: string | null) => sets.find((s) => s.setCode === code)?.name ?? code ?? "";
  const self = me.toLowerCase();
  return list.map((r) => {
    const sealed = r.mode === "sealed" || r.roomType === "sealed";
    const [first, second] = r.players ?? [];
    const games = first?.gameWins != null && second?.gameWins != null ? ([first.gameWins, second.gameWins] as [number, number]) : undefined;
    const full = r.status === "PLAYING";
    return {
      id: r.roomId,
      mode: sealed ? "sealed" : "friend",
      state: full ? "playing" : "open",
      phase: full && r.phase !== "waiting" ? (r.phase ?? undefined) : undefined,
      host: who(first?.handle ?? r.hostPlayerId ?? ""),
      guest: second && who(second.handle),
      bestOf: r.bestOf ?? 1,
      opening: sealed ? undefined : (openingTag(r.openingRule ?? undefined) ?? undefined),
      packs: sealed
        ? r.draftSets?.length
          ? [{ name: draftSetsText(r.draftSets, setName) }]
          : r.sealedPacks?.length
            ? r.sealedPacks.map((p) => ({ name: setName(p.setCode), count: p.count }))
            : [{ name: setName(r.setCode), count: OFFICIAL_PACKS }]
        : undefined,
      draft: r.twoPlayerDraft === true,
      openedAt: time(r.createdAt),
      game:
        r.turn != null || games
          ? { turn: r.turn ?? undefined, score: r.turn != null ? [first?.score ?? 0, second?.score ?? 0] : undefined, games }
          : undefined,
      locked: r.hasPassword === true,
      askPassword: r.requiresJoinPassword === true,
      canJoin: r.canJoin === true,
      mine: (r.players ?? []).some((p) => p.handle.toLowerCase() === self),
      spectators: r.allowSpectators !== false,
      watchable: r.canSpectate === true,
      watchPassword: r.requiresSpectatorPassword === true,
    };
  });
}

/** Which room list a kind of room is: constructed, sealed with each player's own packs, or a two-player draft. */
export type RoomKind = "friend" | "sealed" | "draft";
export const roomKind = (r: HallRoom): RoomKind => (r.draft ? "draft" : r.mode === "sealed" ? "sealed" : "friend");
const KIND_QUERY: Record<RoomKind, RoomQuery> = { friend: { mode: "friend" }, sealed: { mode: "sealed", twoPlayerDraft: false }, draft: { mode: "sealed", twoPlayerDraft: true } };
export const kindQuery = (kind: RoomKind | "all", status: "all" | "open"): RoomQuery => ({
  ...(kind === "all" ? {} : KIND_QUERY[kind]),
  ...(status === "open" ? { status: "WAITING" } : {}),
});

export type RoomList = { rows: RoomRow[]; ready: boolean; failed: boolean; more: (() => void) | null };

/**
 * The rooms `query` asks for, read every four seconds while `active`: the pages read so far, each time from the first
 * page on (#1266), so rooms that closed drop out and none shows twice. `more` reads one page further while there is one.
 */
export function useRoomList(query: RoomQuery, active: boolean, retry = 0): RoomList {
  const key = JSON.stringify(query);
  const [paged, setPaged] = useState({ key, pages: 1 });
  const pages = paged.key === key ? paged.pages : 1;
  const [read, setRead] = useState<{ key: string; rows: RoomRow[]; next: string | null; failed: boolean } | null>(null);
  useEffect(() => {
    if (!active) return;
    let alive = true;
    const load = async () => {
      const rows = new Map<string, RoomRow>();
      let cursor: string | null = null;
      for (let page = 0; page < pages; page++) {
        const got = await client.listRooms({ ...query, ...(cursor ? { cursor } : {}) });
        if (!alive) return;
        if (!got) return setRead((r) => ({ key, rows: r?.key === key ? r.rows : [], next: null, failed: true }));
        for (const row of got.matches) if (!rows.has(row.roomId)) rows.set(row.roomId, row);
        cursor = got.nextCursor;
        if (!cursor) break;
      }
      setRead({ key, rows: [...rows.values()], next: cursor, failed: false });
    };
    void load();
    const timer = setInterval(() => void load(), 4000);
    return () => {
      alive = false;
      clearInterval(timer);
    };
    // The query is read through its key, which changes exactly when it does.
  }, [key, pages, active, retry]);
  const mine = read?.key === key ? read : null;
  return {
    rows: mine?.rows ?? [],
    ready: Boolean(mine),
    failed: mine?.failed ?? false,
    more: mine?.next ? () => setPaged({ key, pages: pages + 1 }) : null,
  };
}

/**
 * How busy the lobby is from the presence list. Two players share a game; a host waiting alone shows as WAITING
 * (#1230), not as in a game. The list does not say which queue a search is in.
 */
export function pulseOf(online: OnlinePlayer[] | null, stats: LobbyStats | null): HallPulse | null {
  if (!online && !stats) return null;
  const playing = online?.filter((p) => p.status === "IN_MATCH").length ?? 0;
  return { online: online?.length, playing: Math.ceil(playing / 2), queued: online?.filter((p) => p.status === "MATCHMAKING").length ?? 0, stats };
}

/** Open rooms first, then games being played; each by when it opened, longest waiting first unless newest is asked. */
export function sortRooms(rooms: HallRoom[], newest = false) {
  const rank = { open: 0, playing: 1 };
  const age = (r: HallRoom) => (r.openedAt == null ? Infinity : newest ? -r.openedAt : r.openedAt);
  return [...rooms].sort((a, b) => rank[a.state] - rank[b.state] || age(a) - age(b));
}

export const bestOfText = (bestOf: number) => (bestOf === 3 ? "三局两胜" : "单局");

/** How long a room has waited, in the largest whole unit. */
export function waited(openedAt: number | undefined, now = Date.now()) {
  if (openedAt == null) return null;
  const min = Math.floor((now - openedAt) / 60_000);
  return min < 1 ? "刚开" : min < 60 ? `等了 ${min} 分钟` : `等了 ${Math.floor(min / 60)} 小时`;
}

/** The one live line a mode card carries; none when nothing is going on there, or nothing is known. */
export function modeLine(mode: string, rooms: HallRoom[], pulse: HallPulse | null, tournaments: TournamentSummary[]): string | null {
  if (mode === "rooms") {
    const open = rooms.filter((r) => r.state === "open").length;
    const playing = rooms.length - open;
    return open ? `${open} 桌等人` : playing ? `${playing} 桌在打` : null;
  }
  const own = pulse?.stats?.modes?.[mode as keyof NonNullable<LobbyStats["modes"]>];
  if (mode === "friend" || mode === "sealed") {
    const open = rooms.filter((r) => r.mode === mode && r.state === "open").length;
    const playing = own?.playing ?? rooms.filter((r) => r.mode === mode && r.state === "playing").length;
    return open ? `${open} 桌等人` : playing ? `${playing} 桌在打` : null;
  }
  if (mode === "ranked" || mode === "quick") return own?.queued ? `${own.queued} 人在排队` : own?.playing ? `${own.playing} 局进行中` : null;
  if (mode === "practice") return own?.playing ? `${own.playing} 人在练` : null;
  if (mode === "tournament") {
    const open = pulse?.stats?.tournament?.registering ?? tournaments.filter((t) => t.status === "Registration").length;
    const running = tournaments.filter((t) => t.status === "Running").length;
    return open ? `${open} 场报名中` : running ? `${running} 场进行中` : null;
  }
  return null;
}

const base = (server: string) => server.replace(/\/$/, "");

/**
 * Reads the lobby's numbers every ten seconds while the lobby is open and in view. A server without them (404) is not
 * asked again until the lobby opens next.
 */
export function useLobbyFeed(server: string) {
  const [stats, setStats] = useState<LobbyStats | null>(null);
  useEffect(() => {
    let alive = true;
    const missing = new Set<string>();
    const read = <T,>(path: string, take: (value: T) => void) => {
      if (missing.has(path)) return;
      void fetch(base(server) + path)
        .then((r) => {
          if (r.status === 404) missing.add(path);
          return r.ok ? (r.json() as Promise<T>) : null;
        })
        .then((value) => alive && value && take(value))
        .catch(() => undefined);
    };
    const tick = () => {
      if (document.hidden) return;
      read<LobbyStats>("/lobby/stats", setStats);
    };
    tick();
    const timer = setInterval(tick, 10_000);
    return () => {
      alive = false;
      clearInterval(timer);
    };
  }, [server]);
  return { stats };
}

/** A match this account may watch now, as the server worked it out for this connection (#1275). */
export const watchableRoom = (room: HallRoom) => room.watchable === true;
