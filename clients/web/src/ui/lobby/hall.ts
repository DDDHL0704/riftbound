import type { OnlinePlayer } from "../../net/client";
import { openingTag } from "../../game/opening";
import type { PublicMatch, SealedSet, TournamentSummary } from "../../game/types";

/*
 * The rooms of one way to play, as the lobby's room wall shows them, and the live numbers on the mode cards. Fields
 * marked "not sent yet" wait for the server; until then the wall leaves out what needs them.
 */

export type HallPlayer = { handle: string; avatarCardNo?: string | null; tier?: string; rating?: number };

export type HallRoom = {
  id: string;
  mode: "friend" | "sealed";
  /** open: a seat is free; playing (not sent yet): both seated, to watch only. */
  state: "open" | "playing";
  host: HallPlayer;
  guest?: HallPlayer;
  bestOf: number;
  /** The opening when it is not the standard one (城市赛 · 后手多抽). */
  opening?: string;
  /** A sealed room's packs, by set name. */
  packs?: { name: string; count: number }[];
  /** Not sent yet: when the room opened, and how far its game is. */
  openedAt?: number;
  game?: { turn: number; score: [number, number] };
};

/**
 * How busy the lobby is: everyone online, games being played and players searching, from the presence list. The
 * list does not say which queue a search is in, so per-mode numbers wait for the server (`perMode`).
 */
export type HallPulse = { online: number; playing: number; queued: number; perMode?: Record<string, { playing?: number; queued?: number; count?: number }> };

/** The open rooms the server lists, with each host's picture and tier when they are online. */
export function hallRooms(list: PublicMatch[], online: OnlinePlayer[] | null, sets: SealedSet[]): HallRoom[] {
  const who = (handle: string): HallPlayer => {
    const p = online?.find((o) => o.handle === handle);
    return { handle, avatarCardNo: p?.avatarCardNo, tier: p?.tier, rating: p?.rating };
  };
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
      packs: sealed ? (r.sealedPacks?.length ? r.sealedPacks.map((p) => ({ name: setName(p.setCode), count: p.count })) : [{ name: setName(r.setCode), count: 6 }]) : undefined,
    };
  });
}

/**
 * Who is online, in a game and searching. Two players share a game; a host waiting in an open room shows as in a
 * game too, so those are left out.
 */
export function pulseOf(online: OnlinePlayer[] | null, rooms: HallRoom[]): HallPulse | null {
  if (!online) return null;
  const waiting = new Set(rooms.filter((r) => r.state !== "playing").map((r) => r.host.handle));
  const playing = online.filter((p) => p.status === "IN_MATCH" && !waiting.has(p.handle)).length;
  return { online: online.length, playing: Math.ceil(playing / 2), queued: online.filter((p) => p.status === "MATCHMAKING").length };
}

/** The open rooms that have waited longest first, then games being played. */
export function sortRooms(rooms: HallRoom[]) {
  const rank = { open: 0, playing: 1 };
  return [...rooms].sort((a, b) => rank[a.state] - rank[b.state] || (a.openedAt ?? Infinity) - (b.openedAt ?? Infinity));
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
  if (mode === "friend" || mode === "sealed") {
    const open = rooms.filter((r) => r.mode === mode && r.state !== "playing").length;
    const playing = rooms.filter((r) => r.mode === mode && r.state === "playing").length;
    return open ? `${open} 桌等人` : playing ? `${playing} 桌在打` : null;
  }
  if (mode === "tournament") {
    const open = tournaments.filter((t) => t.status === "Registration").length;
    const running = tournaments.filter((t) => t.status === "Running").length;
    return open ? `${open} 场报名中` : running ? `${running} 场进行中` : null;
  }
  const own = pulse?.perMode?.[mode];
  if (mode === "ranked" || mode === "quick") return own?.queued ? `${own.queued} 人在排队` : own?.playing ? `${own.playing} 局进行中` : null;
  if (mode === "practice") return own?.count ? `${own.count} 人在练` : null;
  return null;
}
