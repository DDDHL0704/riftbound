import { useEffect, useState } from "react";
import type { OnlinePlayer } from "../../net/client";
import { openingTag } from "../../game/opening";
import { OFFICIAL_PACKS } from "../../game/sealed";
import type { LobbyMatch, LobbyStats, PublicMatch, SealedSet, TournamentSummary } from "../../game/types";

/*
 * The rooms of each way to play, as the lobby's room wall shows them, and the live numbers on the mode cards. Room
 * ages, games being played and per-mode numbers come from fields newer servers send; without them the wall and the
 * cards show what the presence list and the open rooms tell.
 */

export type HallPlayer = { handle: string; avatarCardNo?: string | null; tier?: string; rating?: number };

export type HallRoom = {
  id: string;
  mode: string;
  /** open: a seat is free; playing: both seated, to watch only. */
  state: "open" | "playing";
  host: HallPlayer;
  guest?: HallPlayer;
  /** Known for open rooms only. */
  bestOf?: number;
  /** The opening when it is not the standard one (城市赛 · 后手多抽). */
  opening?: string;
  /** A sealed room's packs, by set name. */
  packs?: { name: string; count: number }[];
  /** A two-player draft (unofficial): a sealed room whose two players pick from one table. */
  draft?: boolean;
  /** Packs on a draft table being played, where the game feed gives only their total. */
  packTotal?: number;
  openedAt?: number;
  game?: { turn: number; score: [number, number]; games?: [number, number] };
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

/** The open rooms the server lists, with each host's picture and tier when they are online. */
export function hallRooms(list: PublicMatch[], online: OnlinePlayer[] | null, sets: SealedSet[]): HallRoom[] {
  const who = playerFrom(online);
  const setName = (code?: string | null) => sets.find((s) => s.setCode === code)?.name ?? code ?? "";
  return list.map((r) => {
    const sealed = r.format === "sealed";
    return {
      id: r.roomId,
      mode: sealed ? "sealed" : "friend",
      state: "open",
      host: who(r.hostPlayerId),
      bestOf: r.bestOf ?? 1,
      opening: sealed ? undefined : (openingTag(r.openingRule) ?? undefined),
      packs: sealed
        ? r.sealedPacks?.length
          ? r.sealedPacks.map((p) => ({ name: setName(p.setCode), count: p.count }))
          : [{ name: setName(r.setCode), count: r.draftPackCount ?? OFFICIAL_PACKS }]
        : undefined,
      draft: r.twoPlayerDraft === true,
      openedAt: time(r.createdAt),
    };
  });
}

// Games the system paired (the queues, tournaments) are nobody's room: the room list leaves them out, and only a
// player's friends see them, from the friend list.
const PAIRED = new Set(["quick", "ranked", "tournament"]);

/** The games being played in rooms players opened, one card each: the first player as host, the second across. */
export function matchRooms(list: LobbyMatch[], online: OnlinePlayer[] | null): HallRoom[] {
  const who = playerFrom(online);
  return list
    .filter((m) => m.players.length === 2 && !PAIRED.has(m.mode))
    .map((m) => ({
      id: m.roomId,
      mode: m.mode,
      state: "playing",
      host: who(m.players[0].handle),
      guest: who(m.players[1].handle),
      openedAt: time(m.startedAt),
      draft: m.twoPlayerDraft === true,
      packTotal: m.draftPackCount,
      game: {
        turn: m.turn,
        score: [m.players[0].score, m.players[1].score],
        games: m.players[0].gameWins != null && m.players[1].gameWins != null ? [m.players[0].gameWins, m.players[1].gameWins] : undefined,
      },
    }));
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
 * Reads the lobby's numbers and the games being played every ten seconds while the lobby is open and in view. A
 * server without them (404) is not asked again until the lobby opens next.
 */
export function useLobbyFeed(server: string) {
  const [stats, setStats] = useState<LobbyStats | null>(null);
  const [matches, setMatches] = useState<LobbyMatch[]>([]);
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
      read<{ matches?: LobbyMatch[] }>("/lobby/matches", (v) => setMatches(v.matches ?? []));
    };
    tick();
    const timer = setInterval(tick, 10_000);
    return () => {
      alive = false;
      clearInterval(timer);
    };
  }, [server]);
  return { stats, matches };
}
