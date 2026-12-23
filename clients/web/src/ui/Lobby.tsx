import { AdminPage } from "./Admin";
import { useEffect, useRef, useState, type CSSProperties } from "react";
import { client, isQuickRoom, readableError, watchRefusal, type ClientState } from "../net/client";
import { cardInfo, useCards } from "../game/cards";
import { DeckPreview } from "./DeckPreview";
import type { PreconstructedDeck, SealedPackChoice, SealedSet, Snapshot, Prompt, UnfinishedMatch } from "../game/types";
import { MIX_MAX_PACKS, MIX_MIN_PACKS, OFFICIAL_PACKS, readPoolInfo, readSealedSetup, rememberSealedSetup, type SealedSetup } from "../game/sealed";
import { DRAFT_ROUNDS, draftSetsText } from "../game/draft";
import { DraftSets } from "./lobby/DraftSets";
import { deckProblems, newDeckFrom, type CustomDeck } from "../game/decks";
import { DeckBuilder } from "./DeckBuilder";
import { RoomCode } from "./RoomCode";
import { preloadArt, smallArt } from "../game/art";
import { enabledCandidate } from "../game/actions";
import { LEVEL_LABEL, startPractice, usePractice } from "../ai/practice";
import type { Level } from "../ai/policy";
import { CitySetup } from "./CitySetup";
import { sideboardDeckProblem, sideboardSplit, isCityRule, takesSideboard, OPENING_HINT, openingTag, type OpeningRule } from "../game/opening";
import { deckSignature, sameAsSubmitted, sameCards } from "../game/matchDeck";
import { PlayOrder, SeriesBattlefield, SeriesScore } from "./Series";
import { chosenDeckId, DeckGrid, deckProblem, ImportDeck, rememberDeck, useAllDecks, usePreconstructed } from "./DeckShelf";
import { Avatar, MatchRow, ProfileSheet, seasonName, tierClass, useLobbyRecords, type Friendship } from "./Profile";
import { Name, useDisplayName, useNameOf } from "./Name";
import { DailyCard } from "./DailyCard";
import { Gallery } from "./Gallery";
import { DeckLibrary } from "./DeckLibrary";
import { DeckPlaza } from "./DeckPlaza";
import { resetGuide } from "./Guide";
import { SettingsPage } from "./Settings";
import { ReportPanel } from "./Account";
import { LegendMeta } from "./Notices";
import type { Ladder, LadderEntry, PlayerMatch, PlayerProfile, TournamentSummary } from "../game/types";
import { BestOfPicker, RulePicker, Seg } from "./Pickers";
import { SocialPanel, useChatUnread } from "./Social";
import { TournamentCall, TournamentPage, TournamentTray } from "./Tournament";
import { bestOfText, hallRooms, modeLine, pulseOf, sortRooms, useLobbyFeed, useRoomList, watchableRoom, type HallRoom } from "./lobby/hall";
import { PasswordBox, passwordOk, refusalText, RoomLockPicker } from "./lobby/RoomLock";
import { LoadFailed, RoomWall, WaitingRow } from "./lobby/RoomWall";
import { Activity } from "./lobby/Activity";
import { useTabAlert } from "./lobby/tabAlert";
import { setLobbyChatOpen, useLobbyChatOpen } from "../game/prefs";
import { hasRanked } from "../game/profile";

const LEVEL_HINT: Record<Level, string> = { easy: "随意出牌和移动，适合第一次上手", normal: "优先铺场，往能赢下的战场推进" };

const vars = (v: Record<string, string | number>) => v as CSSProperties;

// Quick and ranked matches use the standard opening, whose only compensation is the second player's extra rune.
const SECOND_PLAYER_RULE = "后手补偿：第一个回合召出 3 张符文，平时 2 张";

// "rooms" is the list of every room, open or being played, after the ways to play.
type Mode = "ranked" | "quick" | "friend" | "practice" | "sealed" | "tournament" | "rooms";

/**
 * Each way to play is a tile filled with a full-art legend print. `tile` is the point the tile zooms in on, chosen
 * per print so the face shows and the frame and corner icons fall out of view; `origin` places the same art in the
 * open tray.
 */
// The queues first, then the rooms, small tournaments and practice; the list of every room last.
const MODES: { id: Mode; name: string; art: string; origin: string; tile: string }[] = [
  { id: "quick", name: "快速匹配", art: "UNL-226/219", origin: "55% 18%", tile: "80% 17%" },
  { id: "ranked", name: "排位赛", art: "UNL-229/219", origin: "55% 18%", tile: "55% 25%" },
  { id: "sealed", name: "现开赛", art: "UNL-237/219", origin: "58% 18%", tile: "60% 17%" },
  { id: "friend", name: "好友对战", art: "SFD·224/221", origin: "36% 16%", tile: "40% 17%" },
  { id: "tournament", name: "小比赛", art: "UNL-234/219", origin: "55% 18%", tile: "53% 30%" },
  { id: "practice", name: "人机练习", art: "UNL-231/219", origin: "55% 18%", tile: "80% 14%" },
  { id: "rooms", name: "房间列表", art: "UNL-235/219", origin: "60% 20%", tile: "65% 20%" },
];

const MODE_KEY = "riftbound.web.lobbyMode";
const savedMode = (): Mode => {
  const m = localStorage.getItem(MODE_KEY);
  return MODES.some((x) => x.id === m) ? (m as Mode) : "quick";
};

export function LobbyScreen({ state }: { state: ClientState }) {
  useCards();
  const [picked, setPicked] = useState<Mode>(savedMode);
  const [code, setCode] = useState("");
  // Retrying a list the lobby could not read bumps its counter to read again now.
  const [roomsTry, setRoomsTry] = useState(0);
  // Every room players opened, this account's own included (#1266); a hundred to a page holds them all in practice.
  const overview = useRoomList({ limit: 100 }, true, roomsTry);
  const [tournaments, setTournaments] = useState<TournamentSummary[]>([]);
  const [roomRule, setRoomRule] = useState<OpeningRule>("STANDARD");
  const [roomBestOf, setRoomBestOf] = useState<1 | 3>(1);
  // A new room's lock and watchers, shared by the constructed and sealed trays; the password is kept only here.
  const [locked, setLocked] = useState(false);
  const [roomPassword, setRoomPassword] = useState("");
  const [spectators, setSpectators] = useState(true);
  const lock = { password: locked ? roomPassword : undefined, allowSpectators: spectators };
  const lockOk = !locked || passwordOk(roomPassword);
  const lockPicker = (
    <RoomLockPicker locked={locked} password={roomPassword} spectators={spectators} onLocked={setLocked} onPassword={setRoomPassword} onSpectators={setSpectators} />
  );
  // The locked room whose password is being asked, with why it was refused before.
  const [asking, setAsking] = useState<{ roomId: string; note?: string; watch?: boolean } | null>(null);
  const [sets, setSets] = useState<SealedSet[]>([]);
  const [setsRead, setSetsRead] = useState<"loading" | "ok" | "failed">("loading");
  const [setsTry, setSetsTry] = useState(0);
  const [sealedSet, setSealedSet] = useState("");
  const [bestOf, setBestOf] = useState<1 | 3>(1);
  const [mixing, setMixing] = useState(false);
  const [mix, setMix] = useState<Record<string, number>>({});
  const [packCount, setPackCount] = useState(OFFICIAL_PACKS);
  // A two-player draft (unofficial): four packs each, of one set or of a set chosen for each round; always best of three.
  const [drafting, setDrafting] = useState(false);
  const [draftMix, setDraftMix] = useState<string[]>([]);
  // The last sealed room this account opened here: the tray shows it as one line and opens the same again in one
  // click; 修改 brings back the full form, filled in with it.
  const [last, setLast] = useState<SealedSetup | null>(null);
  const [tweaking, setTweaking] = useState(false);
  // Bumped when the header and the ladder should be read again: the player changed their picture, a game ended
  // somewhere, or the lobby came back into view.
  const [version, setVersion] = useState(0);
  const records = useLobbyRecords(state.server, state.handle, version);
  useLadderPulse(state, () => setVersion((v) => v + 1));
  useTabAlert(state);
  const [viewing, setViewing] = useState<string | null>(null);
  // The friend whose conversation the social column shows instead of the lobby chat.
  const [talking, setTalking] = useState<string | null>(null);
  // The deck the player brings to a quick match, a room or practice; rooms start with it (see SetupScreen).
  const { all: decks, loaded, failed: decksFailed } = useAllDecks(state.server);
  const [deckId, setDeckId] = useState(chosenDeckId);
  const [editing, setEditing] = useState<CustomDeck | null>(null);
  // The card gallery, the deck library, the plaza and the admin page replace the lobby while open; settings open over it.
  // Back from a tournament table, the lobby opens on that tournament's page.
  const [tournamentId, setTournamentId] = useState<string | null>(() => client.pendingTournamentPage());
  const [view, setView] = useState<"lobby" | "gallery" | "decks" | "plaza" | "admin" | "tournament">(() => (client.pendingTournamentPage() ? "tournament" : "lobby"));
  useEffect(() => void client.pendingTournamentPage(true), []);
  // The own deck the library opens on to publish, from the plaza's button.
  const [publish, setPublish] = useState<string | undefined>();
  // The preview set the gallery opens on, from the lobby's link to it.
  const [gallerySet, setGallerySet] = useState<string | undefined>();
  // The constructed modes show the chosen deck; 换一套 lists them all.
  const [allDecks, setAllDecks] = useState(false);
  // The chat stands open until the player folds it. Its lines count as read once the newest one is on screen: on a
  // narrower window the chat is below the lobby.
  const chatOpen = useLobbyChatOpen();
  const [unread, seeChat] = useChatUnread(state);
  const [stepsDone, setStepsDone] = useState(firstStepsDone);
  const shown = useRef(view);
  useEffect(() => {
    // Back from the gallery or the decks, ranked games may have finished meanwhile.
    if (view === "lobby" && shown.current !== "lobby") setVersion((v) => v + 1);
    shown.current = view;
  }, [view]);
  // The settings and the feedback box drop below their buttons in the top bar; a click elsewhere closes them.
  const [pop, setPop] = useState<"settings" | "report" | null>(null);
  const [menu, setMenu] = useState(false);
  const [importing, setImporting] = useState(false);
  // A deck that is gone (deleted, or never chosen) falls back to the first one that can be played.
  const deck = decks.find((d) => d.id === deckId) ?? decks.find((d) => !deckProblem(d));
  const choose = (id: string) => {
    setDeckId(id);
    rememberDeck(id);
  };
  useEffect(() => {
    if (loaded && deck && deck.id !== deckId) choose(deck.id);
  }, [loaded, deck, deckId]);
  const problem = deckProblem(deck);
  const blocked = !deck || Boolean(problem);

  // For the tournament card's count; the list itself is read by its tray.
  useEffect(() => {
    let alive = true;
    const read = () => void client.listTournaments().then((r) => alive && r && setTournaments(r.tournaments));
    read();
    const off = client.onTournament(read);
    return () => {
      alive = false;
      off();
    };
  }, [state.server]);

  useEffect(() => {
    let alive = true;
    setSetsRead("loading");
    void client.listSealedSets().then((list) => {
      if (!alive) return;
      setSetsRead(list ? "ok" : "failed");
      if (!list) return;
      setSets(list);
      const saved = readSealedSetup(state.server, state.handle, list);
      setLast(saved);
      if (saved) {
        setMixing(saved.mixed);
        setBestOf(saved.bestOf);
        setDrafting(Boolean(saved.draftSets));
        if (saved.draftSets) {
          if (saved.mixed) setDraftMix(saved.draftSets);
          else setSealedSet(saved.draftSets[0]);
        } else if (saved.mixed) setMix(Object.fromEntries(list.map((s) => [s.setCode, saved.packs.find((p) => p.setCode === s.setCode)?.count ?? 0])));
        else {
          setSealedSet(saved.packs[0].setCode);
          setPackCount(saved.packs[0].count);
        }
      }
      setSealedSet((current) => current || list[0]?.setCode || "");
      setDraftMix((current) => (current.length ? current : list.length ? Array.from({ length: DRAFT_ROUNDS }, (_, i) => list[i % list.length].setCode) : []));
      // Start the mix as an even split of the first two sets, which adds up to the official six.
      setMix((current) => (Object.keys(current).length ? current : Object.fromEntries(list.map((s, i) => [s.setCode, i < 2 ? (list.length > 1 ? 3 : 6) : 0]))));
    });
    return () => {
      alive = false;
    };
  }, [state.server, state.handle, setsTry]);

  const matching = state.phase === "matchmaking";
  const queue: Mode = state.queue === "ranked" ? "ranked" : "quick";
  // A server that answers with no sets has no sealed play; while the sets load, or when they could not be read, the
  // card stays so the way in does not vanish.
  const modes = MODES.filter((m) => m.id !== "sealed" || sets.length > 0 || setsRead !== "ok");
  // While a search runs its tray stays open, since that is where it is cancelled.
  const mode: Mode = matching ? queue : modes.some((m) => m.id === picked) ? picked : "quick";
  const pickMode = (m: Mode) => {
    setPicked(m);
    localStorage.setItem(MODE_KEY, m);
  };
  const packs: SealedPackChoice[] = sets.flatMap((s) => ((mix[s.setCode] ?? 0) > 0 ? [{ setCode: s.setCode, count: mix[s.setCode] }] : []));
  const mixTotal = packs.reduce((a, p) => a + p.count, 0);
  const mixOk = mixTotal >= MIX_MIN_PACKS && mixTotal <= MIX_MAX_PACKS;
  const bump = (setCode: string, by: number) => setMix((m) => ({ ...m, [setCode]: Math.max(0, Math.min(MIX_MAX_PACKS, (m[setCode] ?? 0) + by)) }));
  // Six packs of one set stay the official room; any other count is sent as a one-set pack list.
  const singlePacks = packCount === OFFICIAL_PACKS ? undefined : [{ setCode: sealedSet, count: packCount }];
  const glow = cardInfo(MODES.find((m) => m.id === mode)?.art)?.image;
  // Each way to play with rooms shows its own on a wall of room cards, and every mode card says how busy it is.
  const feed = useLobbyFeed(state.server);
  const toRooms = (rows: typeof overview.rows) => hallRooms(rows, state.online, sets, state.handle);
  const hall = toRooms(overview.rows);
  const pulse = pulseOf(state.online, feed.stats);
  // A locked room asks its password first; a refusal the list did not foresee asks it then.
  const join = async (roomId: string, ask = hall.find((r) => r.id === roomId)?.askPassword) => {
    if (ask) return setAsking({ roomId });
    const refused = await client.joinRoom(roomId);
    if (refused) setAsking({ roomId, note: refusalText(refused) });
  };
  const joinRoom = (room: HallRoom) => void join(room.id, !room.mine && room.askPassword);
  // A waiting host's row in the social column joins their table.
  const tables = Object.fromEntries(hall.filter((r) => r.state === "open" && !r.mine && r.canJoin).map((r) => [r.host.handle, () => joinRoom(r)]));
  // Watching a locked room asks its password first, as sitting down does.
  const watch = async (roomId: string, ask = false) => {
    if (ask) return setAsking({ roomId, watch: true });
    const code = await client.watchRoom(roomId);
    if (code === "ROOM_PASSWORD_REQUIRED") setAsking({ roomId, watch: true });
    else if (code) client.toast(watchRefusal(code), "info");
  };
  const watchRoom = (room: HallRoom) => void watch(room.id, room.watchPassword);
  // A friend's row leads to the match they play: a quick or ranked one from the friend list, a room of their own from
  // the room list (both players' rows lead there).
  const watchable: Record<string, () => void> = Object.fromEntries(
    hall.filter(watchableRoom).flatMap((r) => [r.host, r.guest].flatMap((p) => (p ? [[p.handle, () => watchRoom(r)] as const] : []))),
  );
  for (const f of state.friends ?? []) if (f.canSpectate && f.roomId) watchable[f.handle] = () => void watch(f.roomId!);
  const createFriendRoom = () => void client.createRoom(roomRule, roomBestOf, false, lock);
  // The server first says what the number opens (#1225): a tournament seat is claimed from its event, which knows
  // the pairing; a wrong number gets the server's own message.
  const [checking, setChecking] = useState(false);
  const enterRoom = async () => {
    setChecking(true);
    const room = await client.previewRoom(code.trim().toUpperCase());
    setChecking(false);
    if (!room) return;
    if (room.roomType === "tournament") {
      pickMode("tournament");
      client.toast("这是小比赛的房间，请在赛事里领取席位。", "info");
      return;
    }
    setCode("");
    const mine = room.players?.some((p) => p.handle.toLowerCase() === state.handle.toLowerCase());
    // A match under way that this account may watch is watched; any other code is a seat to take.
    if (room.canSpectate) return void watch(room.roomId, room.requiresSpectatorPassword);
    void join(room.roomId, room.requiresJoinPassword ?? (room.hasPassword && !mine));
  };
  // Only a room the server actually opened becomes the one to repeat.
  const createSealed = () => {
    const setup: SealedSetup = drafting
      ? { mixed: mixing, packs: [], bestOf: 3, draftSets: mixing ? draftMix : Array.from({ length: DRAFT_ROUNDS }, () => sealedSet) }
      : { mixed: mixing, packs: mixing ? packs : [{ setCode: sealedSet, count: packCount }], bestOf };
    void (
      drafting
        ? client.createDraftRoom(mixing ? draftMix : sealedSet, lock)
        : mixing
          ? client.createSealedRoom(null, bestOf, packs, undefined, lock)
          : client.createSealedRoom(singlePacks ? null : sealedSet, bestOf, singlePacks, undefined, lock)
    ).then((id) => id && rememberSealedSetup(state.server, state.handle, setup));
  };
  const repeating = Boolean(last) && !tweaking;
  // A mix outside 6–12 packs (or no set yet) cannot open a room from either button.
  const sealedReady = !mixing ? Boolean(sealedSet) : drafting ? draftMix.length === DRAFT_ROUNDS : mixOk;
  const joinable = (r: HallRoom) => !matching && (r.mine || (r.canJoin && (r.mode === "sealed" || !blocked)));
  // The one table to offer at the top of the tray: the longest wait under the open way to play, else anywhere; a
  // locked one is for whoever has its password. The other rooms are in the room list.
  const seats = sortRooms(hall.filter((r) => r.state === "open" && !r.mine && !r.locked && joinable(r)));
  const waiting = mode === "rooms" ? undefined : (seats.find((r) => r.mode === mode) ?? seats[0]);
  const newcomer = Boolean(records.profile && records.profile.totalMatches < 3 && !stepsDone);
  // The open way to play's own button is always the brass one, whatever else waits for the player: a match to go back
  // to, a table to join and a newcomer's first game each say so in their own row. Greyed out, it says why beside it.
  const go = "btn btn--primary tray__go";
  const noDeck = problem ? `这套卡组还不完整：${problem}` : deck ? null : loaded ? "还没有能用的卡组。" : decksFailed ? "卡组没有读到，刷新页面再试。" : null;
  const badLock = lockOk ? null : "房间密码要 4–32 个字。";
  const editDeck = (d: PreconstructedDeck) => setEditing("custom" in d ? (d as CustomDeck) : newDeckFrom(d));
  useEffect(() => {
    if (!pop && !menu) return;
    const close = () => {
      setPop(null);
      setMenu(false);
    };
    window.addEventListener("click", close);
    return () => window.removeEventListener("click", close);
  }, [pop, menu]);

  if (editing)
    return (
      <DeckBuilder
        initial={editing}
        onClose={() => setEditing(null)}
        onUse={() => {
          choose(editing.id);
          setEditing(null);
        }}
      />
    );
  if (view === "gallery")
    return (
      <Gallery
        preview={gallerySet}
        onClose={() => {
          setGallerySet(undefined);
          setView("lobby");
        }}
      />
    );
  const openTournament = (id: string) => {
    setTournamentId(id);
    setView("tournament");
  };
  const activity = (
    <Activity
      server={state.server}
      tournaments={tournaments}
      onPreview={(set) => {
        setGallerySet(set);
        setView("gallery");
      }}
      onTournament={openTournament}
    />
  );
  // Publishing starts on the deck's own page: the one chosen here if it can be published, else the player's first that
  // can. An unfinished one says there what it lacks; without any, one is built first.
  const publishOwn = () => {
    const own = decks.filter((d) => "custom" in d);
    const ready = own.filter((d) => !deckProblem(d));
    const pick = ready.find((d) => d.id === deck?.id) ?? ready[0] ?? own[0] ?? newDeckFrom();
    setPublish(pick.id);
    setView("decks");
    if (!own.length) setEditing(pick as CustomDeck);
  };
  if (view === "plaza") return <DeckPlaza server={state.server} handle={state.handle} onPublish={publishOwn} onClose={() => setView("lobby")} />;
  if (view === "admin" && state.admin) return <AdminPage onClose={() => setView("lobby")} />;
  if (view === "tournament" && tournamentId)
    return <TournamentPage id={tournamentId} state={state} deck={deck} onClose={() => setView("lobby")} />;
  if (view === "decks")
    return (
      <DeckLibrary
        decks={decks}
        chosen={deck?.id}
        publish={publish}
        onChoose={(id) => {
          choose(id);
          setView("lobby");
        }}
        onEdit={(d) => {
          setPublish((id) => (id === d.id ? id : undefined));
          setEditing(d);
        }}
        onClose={() => setView("lobby")}
      />
    );

  const ranked = records.profile !== null && hasRanked(records.profile);
  const recent = records.profile && records.matches.length > 0 && <Recent matches={records.matches} rows={ranked ? 3 : 6} onMore={() => setViewing(state.handle)} />;

  return (
    <main className="gate gate--lobby">
      {/* The open card's art, blurred far out, tints the page behind everything. */}
      {glow && <img key={glow} className="lobby__glow" src={glow} alt="" aria-hidden draggable={false} />}
      <div className={`lobby-shell${state.online ? " lobby-shell--social" : ""}`}>
      <header className="lobby__bar">
        <h1 className="gate__title lobby__title">符文战场</h1>
        {/* Beside the title; on a narrow window the entries and the room number wait behind 菜单. */}
        <button
          className="lobby__menu"
          aria-expanded={menu}
          onClick={(e) => {
            e.stopPropagation();
            setMenu(!menu);
          }}
        >
          菜单{unread > 0 && <i className="social__dot" aria-label={`${unread} 条未读`} />}
        </button>
        <div className={`lobby__entries${menu ? " is-open" : ""}`}>
          <nav className="lobby__nav">
            <button onClick={() => setView("gallery")}>卡牌图鉴</button>
            <button onClick={() => (setPublish(undefined), setView("decks"))}>我的卡组</button>
            <button onClick={() => setView("plaza")}>卡组广场</button>
            {state.admin && <button onClick={() => setView("admin")}>管理</button>}
            {/* Where the social column falls below the lobby, the chat opens from the top. */}
            {state.online && (
              <button
                className="lobby__chatlink"
                onClick={() => {
                  setLobbyChatOpen(true);
                  setTalking(null);
                  requestAnimationFrame(() => document.getElementById("lobby-chat")?.scrollIntoView({ behavior: "smooth", block: "start" }));
                }}
              >
                聊天{unread > 0 && <i className="social__dot" aria-label={`${unread} 条未读`} />}
              </button>
            )}
            {(["report", "settings"] as const).map((p) => (
              <span key={p} className="lobby__settings">
                <button
                  aria-expanded={pop === p}
                  onClick={(e) => {
                    e.stopPropagation();
                    setPop(pop === p ? null : p);
                  }}
                >
                  {p === "report" ? "反馈" : "设置"}
                </button>
                {pop === p && (p === "report" ? <ReportPanel lobby onClose={() => setPop(null)} /> : <SettingsPage avatarCardNo={records.profile?.avatarCardNo ?? null} onClose={() => setPop(null)} onChanged={() => setVersion((v) => v + 1)} />)}
              </span>
            ))}
          </nav>
          {/* A room number a friend sent opens their room from any mode; a constructed deck is picked in the room. */}
          <form
            className="lobby__code"
            onClick={(e) => e.stopPropagation()}
            onSubmit={(e) => {
              e.preventDefault();
              void enterRoom();
            }}
          >
            <input className="input" value={code} onChange={(e) => setCode(e.target.value)} placeholder="房间号" aria-label="房间号" />
            <button className="btn btn--small" type="submit" disabled={matching || checking || !code.trim()}>
              进房
            </button>
          </form>
        </div>
        <Me handle={state.handle} profile={records.profile} onOpen={() => setViewing(state.handle)} />
      </header>
      <div className="lobby">
        {state.tournamentMatch && <TournamentCall target={state.tournamentMatch} disabled={matching} className="tcall--lobby" />}
        <Unfinished handle={state.handle} disabled={matching} />
        {newcomer && <FirstSteps disabled={matching || blocked} onDismiss={() => setStepsDone(true)} />}
        <div className="modebar" role="tablist" aria-label="玩法">
          {modes.map((m) => {
            const art = cardInfo(m.art)?.image;
            const line = modeLine(m.id, hall, pulse, tournaments);
            return (
              <button
                key={m.id}
                id={`mode-${m.id}`}
                role="tab"
                aria-selected={mode === m.id}
                aria-controls={`tray-${m.id}`}
                className={`modebar__item${m.id === "rooms" ? " modebar__item--rooms" : ""}`}
                style={vars({ "--tile": m.tile })}
                disabled={matching && m.id !== queue}
                onClick={() => pickMode(m.id)}
              >
                {art && <img className="modebar__art" src={art} alt="" draggable={false} />}
                <span>{m.name}</span>
                {line && <span className="modebar__live">{line}</span>}
              </button>
            );
          })}
        </div>
        <div className="tray">
          {/* The open way to play's art, faded in from the right, behind its options. */}
          {glow && <img key={glow} className="tray__art" src={glow} alt="" aria-hidden draggable={false} style={vars({ "--origin": MODES.find((m) => m.id === mode)?.origin ?? "50% 20%" })} />}
          {waiting && <WaitingRow room={waiting} onJoin={joinRoom} />}
          <div id="tray-ranked" role="tabpanel" aria-labelledby="mode-ranked" className="tray__panel" hidden={mode !== "ranked"}>
            <p className="tray__rule">{SECOND_PLAYER_RULE}</p>
            {matching ? (
              <>
                <span className="tray__wait">
                  <span className="pulse" aria-hidden /> {state.queued ? "正在寻找积分相近的对手…" : "正在加入队列…"}
                </span>
                <button className="btn tray__go" disabled={!state.queued} onClick={() => void client.cancelMatch()}>
                  取消匹配
                </button>
              </>
            ) : (
              <>
                <Why text={noDeck} />
                <button className={go} disabled={blocked} onClick={() => deck && void client.rankedMatch(deck)}>
                  开始排位
                </button>
              </>
            )}
          </div>
          <div id="tray-quick" role="tabpanel" aria-labelledby="mode-quick" className="tray__panel" hidden={mode !== "quick"}>
            <p className="tray__rule">{SECOND_PLAYER_RULE}</p>
            {matching ? (
              <>
                <span className="tray__wait">
                  <span className="pulse" aria-hidden /> {state.queued ? "正在寻找对手…" : "正在加入队列…"}
                </span>
                <button className="btn tray__go" disabled={!state.queued} onClick={() => void client.cancelMatch()}>
                  取消匹配
                </button>
              </>
            ) : (
              <>
                <Why text={noDeck} />
                <button className={go} disabled={blocked} onClick={() => deck && void client.quickMatch(deck)}>
                  开始匹配
                </button>
              </>
            )}
          </div>
          <div id="tray-friend" role="tabpanel" aria-labelledby="mode-friend" className="tray__panel" hidden={mode !== "friend"}>
            <RulePicker value={roomRule} onChange={setRoomRule} />
            <BestOfPicker value={roomBestOf} onChange={setRoomBestOf} />
            {lockPicker}
            <Why text={noDeck ?? badLock} />
            <button className={go} disabled={matching || blocked || !lockOk} onClick={createFriendRoom}>
              创建房间
            </button>
          </div>
          <PracticeTray server={state.server} disabled={matching || blocked} hidden={mode !== "practice"} why={noDeck} />
          {sets.length === 0 && setsRead !== "ok" && (
            <div id="tray-sealed" role="tabpanel" aria-labelledby="mode-sealed" className="tray__panel" hidden={mode !== "sealed"}>
              {setsRead === "failed" ? <LoadFailed text="现开系列没有读到。" onRetry={() => setSetsTry((n) => n + 1)} /> : <span className="muted">正在读取现开系列…</span>}
            </div>
          )}
          {sets.length > 0 && (
            <div id="tray-sealed" role="tabpanel" aria-labelledby="mode-sealed" className="tray__panel" hidden={mode !== "sealed"}>
              {repeating && last ? (
                <>
                  <span className="rcard__terms tray__last">
                    {last.draftSets && <span>两人轮抽</span>}
                    {last.draftSets && <span>{draftSetsText(last.draftSets, (code) => sets.find((s) => s.setCode === code)?.name ?? code)}</span>}
                    {last.packs.map((p) => (
                      <span key={p.setCode} className="rcard__pack">
                        {sets.find((s) => s.setCode === p.setCode)?.name ?? p.setCode} <b>{p.count}</b>
                      </span>
                    ))}
                    <span>{bestOfText(last.bestOf)}</span>
                  </span>
                  <button className="btn btn--ghost btn--small" onClick={() => setTweaking(true)}>
                    修改
                  </button>
                </>
              ) : (
                <>
                  <Seg
                    label="玩法"
                    value={drafting ? "draft" : "solo"}
                    options={[
                      ["solo", "各自开包"],
                      ["draft", "两人轮抽"],
                    ]}
                    onChange={(v) => setDrafting(v === "draft")}
                  />
                  <Seg
                    label="卡包"
                    value={mixing ? "mix" : "one"}
                    options={[
                      ["one", "单一系列"],
                      ["mix", "自由组合"],
                    ]}
                    onChange={(v) => setMixing(v === "mix")}
                  />
                  {mixing && drafting ? (
                    <DraftSets sets={sets} value={draftMix} onChange={setDraftMix} />
                  ) : mixing ? (
                    <div className="tray__mix" aria-label="卡包组合">
                      {sets.map((s) => (
                        <span key={s.setCode} className={`mix${(mix[s.setCode] ?? 0) > 0 ? " mix--on" : ""}`}>
                          <span>{s.name}</span>
                          <button className="mix__step" aria-label={`${s.name}少一包`} disabled={(mix[s.setCode] ?? 0) === 0} onClick={() => bump(s.setCode, -1)}>
                            −
                          </button>
                          <b>{mix[s.setCode] ?? 0}</b>
                          <button className="mix__step" aria-label={`${s.name}多一包`} disabled={mixTotal >= MIX_MAX_PACKS} onClick={() => bump(s.setCode, 1)}>
                            ＋
                          </button>
                        </span>
                      ))}
                      <span className={`small${mixOk ? " muted" : " mix__bad"}`}>
                        共 {mixTotal} 包{mixOk ? "" : `，需 ${MIX_MIN_PACKS}–${MIX_MAX_PACKS} 包`}
                      </span>
                    </div>
                  ) : (
                    <>
                      <Seg label="系列" value={sealedSet} options={sets.map((s) => [s.setCode, s.name] as const)} onChange={setSealedSet} />
                      {!drafting && (
                        <span className="mix mix--on mix--count" aria-label="包数">
                          <button className="mix__step" aria-label="少一包" disabled={packCount <= MIX_MIN_PACKS} onClick={() => setPackCount((n) => n - 1)}>
                            −
                          </button>
                          <b>{packCount}</b> 包
                          <button className="mix__step" aria-label="多一包" disabled={packCount >= MIX_MAX_PACKS} onClick={() => setPackCount((n) => n + 1)}>
                            ＋
                          </button>
                        </span>
                      )}
                    </>
                  )}
                  {!drafting && <BestOfPicker value={bestOf} onChange={setBestOf} />}
                </>
              )}
              {lockPicker}
              <Why text={badLock} />
              <button className={go} disabled={matching || !sealedReady || !lockOk} onClick={createSealed}>
                {repeating ? "照上次开新包" : drafting ? "创建轮抽房间" : "创建现开房间"}
              </button>
              {drafting ? (
                !repeating && <p className="tray__note">非官方玩法：每人 4 包，各选一张就交换手里的包，选满 52 张组牌，三局两胜</p>
              ) : (
                mixing && (
                  <p className="tray__note">
                    非官方玩法，合计 {MIX_MIN_PACKS}–{MIX_MAX_PACKS} 包，双方相同
                  </p>
                )
              )}
            </div>
          )}
          <div id="tray-rooms" role="tabpanel" aria-labelledby="mode-rooms" className="tray__panel" hidden={mode !== "rooms"}>
            <RoomWall
              rooms={hall}
              complete={!overview.more}
              more={overview.more}
              toRooms={toRooms}
              active={mode === "rooms"}
              canJoin={joinable}
              onJoin={joinRoom}
              onWatch={watchRoom}
              failed={overview.failed}
              retry={roomsTry}
              onRetry={() => setRoomsTry((n) => n + 1)}
            />
          </div>
          <TournamentTray
            hidden={mode !== "tournament"}
            disabled={matching}
            deck={deck}
            online={state.online}
            onOpen={openTournament}
          />
          {mode !== "sealed" && mode !== "rooms" && (
            <section className="tray__decks" aria-label="卡组">
              <DeckGrid
                decks={allDecks || !deck ? decks : [deck]}
                selected={deck?.id}
                disabled={matching}
                compact
                onPick={(id) => {
                  choose(id);
                  setAllDecks(false);
                }}
              />
              <div className="tray__tools">
                {decks.length > 1 && (
                  <button className="btn btn--ghost btn--small" disabled={matching} aria-expanded={allDecks} onClick={() => setAllDecks(!allDecks)}>
                    {allDecks ? "收起" : "换一套"}
                  </button>
                )}
                {deck && (
                  <button className="btn btn--ghost btn--small" disabled={matching} onClick={() => editDeck(deck)}>
                    {"custom" in deck ? "编辑这套" : "复制并编辑"}
                  </button>
                )}
                <button className="btn btn--ghost btn--small" disabled={matching} onClick={() => setEditing(newDeckFrom())}>
                  新建卡组
                </button>
                <button className="btn btn--ghost btn--small" disabled={matching} aria-expanded={importing} onClick={() => setImporting(!importing)}>
                  导入卡组
                </button>
              </div>
              {importing && (
                <ImportDeck
                  onCancel={() => setImporting(false)}
                  onImported={(d) => {
                    setImporting(false);
                    setEditing(d);
                  }}
                />
              )}
            </section>
          )}
        </div>
        {/* What is coming up sits above the chat in the social column; without one, beside the recent games. */}
        <div className="lobby__now">
          {ranked && recent}
          {!state.online && activity}
        </div>
        {/* The ladder has this half's left side for a player who has played ranked; until then it is one line, and the
            recent games stand there instead. */}
        <div className="lobby__info">
          {ranked
            ? records.ladder && (
                <div className="standing">
                  {records.profile && <SeasonBar ladder={records.ladder} profile={records.profile} />}
                  <Records ladder={records.ladder} handle={state.handle} onOpen={setViewing} />
                </div>
              )
            : recent}
          <DailyCard />
          {records.profile && !ranked && records.ladder && <SeasonLine ladder={records.ladder} handle={state.handle} onOpen={setViewing} />}
          <LegendMeta server={state.server} />
        </div>
      </div>
      <SocialPanel
        state={state}
        onOpen={setViewing}
        talking={talking}
        onTalk={setTalking}
        chatOpen={chatOpen}
        onChat={setLobbyChatOpen}
        onSeen={seeChat}
        unread={unread}
        extra={activity}
        tables={tables}
        watchable={watchable}
      />
      </div>
      {asking && <PasswordBox key={asking.roomId} roomId={asking.roomId} note={asking.note} watch={asking.watch} onClose={() => setAsking(null)} />}
      {viewing && (
        <ProfileSheet
          key={viewing}
          server={state.server}
          handle={viewing}
          own={viewing === state.handle}
          friendship={friendship(state, viewing)}
          onTalk={() => {
            setTalking(viewing);
            setViewing(null);
          }}
          onClose={() => setViewing(null)}
          onChanged={() => setVersion((v) => v + 1)}
        />
      )}
    </main>
  );
}

/** Why the main button beside it is greyed out. */
function Why({ text }: { text: string | null }) {
  return text ? (
    <span className="warn small tray__why" role="status">
      {text}
    </span>
  ) : null;
}

const RESUME_ERRORS: Record<string, string> = { SNAPSHOT_MISSING: "没有可用的存档", SNAPSHOT_INCOMPATIBLE: "存档和当前版本不兼容" };

/**
 * This player's unfinished matches on a development server with saves (ADR 0008). A match the running build
 * still loads is joined again; one saved by another build can be continued in a new room from its last
 * snapshot (续开). A sealed room this browser played can also open a new room with the same pools, carrying
 * the deck built there (ADR 0009). Any entry can be removed for both players; the server cleans up the obviously
 * dead ones by itself. The list is absent when there is nothing unfinished. The first read after a server restart
 * can take many seconds, so a read that lasts over a second says so instead of looking like an empty list.
 */
function Unfinished({ handle, disabled }: { handle: string; disabled: boolean }) {
  const nameOf = useNameOf();
  const [list, setList] = useState<UnfinishedMatch[]>([]);
  const [read, setRead] = useState<"slow" | "failed" | null>(null);
  const [tries, setTries] = useState(0);
  const [busy, setBusy] = useState(false);
  // Removal deletes the match for the other player too: the row says so and asks again (P1-08).
  const [confirming, setConfirming] = useState<string | null>(null);
  useEffect(() => {
    let alive = true;
    const timer = window.setTimeout(() => setRead("slow"), 1000);
    void client.listUnfinished().then((l) => {
      if (!alive) return;
      window.clearTimeout(timer);
      setRead(l ? null : "failed");
      setList(l ?? []);
    });
    return () => {
      alive = false;
      window.clearTimeout(timer);
    };
  }, [handle, tries]);
  // A retry says it is reading at once: its row is already there, so nothing flashes in.
  const retry = () => {
    setRead("slow");
    setTries((n) => n + 1);
  };
  if (read)
    return (
      <ul className="rooms rooms--mine" aria-label="未完成的对局">
        <li>{read === "slow" ? <span className="muted">正在读取未完成的对局…</span> : <LoadFailed text="未完成的对局没有读到。" onRetry={retry} />}</li>
      </ul>
    );
  if (!list.length) return null;
  const run = async (task: () => Promise<unknown>) => {
    setBusy(true);
    try {
      await task();
    } finally {
      setBusy(false);
    }
  };
  return (
    <ul className="rooms rooms--mine" aria-label="未完成的对局">
      {list.map((m) => {
        const others = m.players.map((p) => p.playerId).filter((id) => id !== handle).map(nameOf);
        const pool = readPoolInfo(m.roomId, handle);
        return (
          <li key={m.roomId}>
            <RoomCode className="rooms__code" code={m.roomId} />
            <span className="muted">
              {others.length ? `对 ${others.join("、")}` : "等待对手"} · {new Date(m.updatedAt).toLocaleString("zh-CN", { month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit" })}
            </span>
            {confirming === m.roomId ? (
              <>
                <span className="warn small">移除后，双方都不能再继续这局。</span>
                <button className="btn btn--small btn--ghost" disabled={busy} onClick={() => setConfirming(null)}>
                  取消
                </button>
                <button
                  className="btn btn--small btn--danger"
                  disabled={disabled || busy}
                  onClick={() =>
                    void run(async () => {
                      setConfirming(null);
                      if (await client.removeUnfinished(m.roomId)) setList((l) => l.filter((x) => x.roomId !== m.roomId));
                    })
                  }
                >
                  确认移除
                </button>
              </>
            ) : m.canRecoverDirectly ? (
              <button className="btn btn--small btn--primary" disabled={disabled || busy} onClick={() => void run(() => client.joinRoom(m.roomId))}>
                回到对局
              </button>
            ) : m.canResume ? (
              <button className="btn btn--small btn--primary" disabled={disabled || busy} onClick={() => void run(() => client.resumeMatch(m.roomId))}>
                续开
              </button>
            ) : (
              <span className="muted small">{RESUME_ERRORS[m.resumeError ?? ""] ?? "暂时无法继续"}</span>
            )}
            {confirming !== m.roomId && pool && !m.canRecoverDirectly && (
              <button
                className="btn btn--small"
                disabled={disabled || busy}
                onClick={() => void run(() => client.createSealedRoom(pool.setCode, pool.bestOf, pool.packs, m.roomId))}
              >
                同卡池开新房
              </button>
            )}
            {confirming !== m.roomId && (
              <button className="btn btn--small btn--ghost" disabled={disabled || busy} onClick={() => setConfirming(m.roomId)}>
                移除
              </button>
            )}
          </li>
        );
      })}
    </ul>
  );
}

/** The player's picture, name, tier and rating; it opens their card. */
function Me({ handle, profile, onOpen }: { handle: string; profile: PlayerProfile | null; onOpen: () => void }) {
  const name = useDisplayName(handle);
  return (
    <button className="lobby__me" onClick={onOpen}>
      <Avatar cardNo={profile?.avatarCardNo} name={name} size={40} />
      <strong>
        <Name handle={handle} />
      </strong>
      {profile && (
        <span>
          <span className={tierClass(profile.tier)}>{profile.tier}</span> <b>{profile.rating}</b>
        </span>
      )}
    </button>
  );
}

/**
 * Calls back shortly after anyone online leaves a game, so a player waiting in the lobby sees the ladder move when
 * friends finish a ranked match (AUD-012). Presence does not say which games were ranked; reading the ladder again
 * is cheap. The wait gives the server time to settle the ratings, and games ending together make one read.
 */
function useLadderPulse(state: ClientState, onEnded: () => void) {
  const playing = useRef<Set<string>>(new Set());
  const timer = useRef<number | null>(null);
  const callback = useRef(onEnded);
  callback.current = onEnded;
  useEffect(() => {
    if (!state.online) return;
    // A stranger in a ranked game shows as BUSY.
    const now = new Set(state.online.filter((p) => p.status === "IN_MATCH" || p.status === "BUSY").map((p) => p.handle));
    const ended = [...playing.current].some((h) => !now.has(h));
    playing.current = now;
    if (ended && timer.current === null)
      timer.current = window.setTimeout(() => {
        timer.current = null;
        callback.current();
      }, 2000);
  }, [state.online]);
  useEffect(
    () => () => {
      if (timer.current !== null) clearTimeout(timer.current);
    },
    [],
  );
}

/** The newest `rows` finished matches; the rest are on the player's own card. */
function Recent({ matches, rows, onMore }: { matches: PlayerMatch[]; rows: number; onMore: () => void }) {
  return (
    <section className="records recent">
      <ul className="records__list">
        {matches.slice(0, rows).map((m) => (
          <MatchRow key={m.roomId + m.finishedAtUtc} m={m} />
        ))}
      </ul>
      {matches.length > rows && (
        <button className="btn btn--ghost btn--small recent__more" onClick={onMore}>
          更多战绩
        </button>
      )}
    </section>
  );
}

/** The season in one line, for a player who has not played ranked yet; the ladder opens under it once anyone is on it. */
function SeasonLine({ ladder, handle, onOpen }: { ladder: Ladder; handle: string; onOpen: (handle: string) => void }) {
  const [open, setOpen] = useState(false);
  const listed = ladder.entries.length > 0;
  return (
    <div className="standing seasonline">
      <div className="seasonline__row">
        <SeasonWhen ladder={ladder} />
        {listed ? (
          <button className="btn btn--ghost btn--small" aria-expanded={open} onClick={() => setOpen(!open)}>
            {open ? "收起天梯" : "看天梯"}
          </button>
        ) : (
          <span className="muted small">还没有人打排位</span>
        )}
      </div>
      {listed && open && <Records ladder={ladder} handle={handle} onOpen={onOpen} />}
    </div>
  );
}

/**
 * This season's ladder: the top 50 and, when the player is ranked lower, their own row after them; any row opens that
 * player's card.
 */
function Records({ ladder, handle, onOpen }: { ladder: Ladder; handle: string; onOpen: (handle: string) => void }) {
  const nameOf = useNameOf();
  const me = ladder?.me && !ladder.entries.some((e) => e.playerId === handle) ? ladder.me : null;
  const row = (e: LadderEntry) => (
    <li key={e.playerId} className={e.playerId === handle ? "is-me" : ""}>
      <button onClick={() => onOpen(e.playerId)}>
        <span className="records__rank">{e.rank}</span>
        <span className="ladder__who">
          <Avatar cardNo={e.avatarCardNo} name={nameOf(e.playerId)} size={24} />
          <Name handle={e.playerId} className="records__opp" />
        </span>
        <span className={tierClass(e.tier)}>{e.tier}</span>
        <b className="records__score">{e.rating}</b>
        <span className="muted">
          {e.wins} 胜 {e.losses} 负
        </span>
      </button>
    </li>
  );
  return (
    <section className="records">
      <div>
        <h2>天梯</h2>
        {ladder.entries.length ? (
          <ol className="records__board ladder">
            {ladder.entries.map(row)}
            {me && row(me)}
          </ol>
        ) : (
          <p className="muted small">这个赛季还没有人打排位。</p>
        )}
      </div>
    </section>
  );
}

// Where each tier starts (Ladder.Tier on the server); 王者 is the top three of 大师, so it has no score of its own.
// 黑铁 has no floor; the bar measures it from 800.
const TIER_FLOORS: [string, number][] = [
  ["黑铁", 800],
  ["青铜", 900],
  ["白银", 1000],
  ["黄金", 1100],
  ["铂金", 1200],
  ["钻石", 1300],
  ["大师", 1450],
];

/** How far the player is through their tier, and what the next step asks. */
function tierProgress(rating: number, tier: string) {
  const i = TIER_FLOORS.findIndex(([name]) => name === tier);
  if (tier === "王者") return { share: 1, next: "本赛季最高段位" };
  if (i < 0 || i === TIER_FLOORS.length - 1) return { share: 1, next: "大师前三名即为王者" };
  const [, floor] = TIER_FLOORS[i];
  const [nextName, nextFloor] = TIER_FLOORS[i + 1];
  return { share: Math.min(1, Math.max(0, (rating - floor) / (nextFloor - floor))), next: `再得 ${nextFloor - rating} 分升${nextName}` };
}

function SeasonWhen({ ladder }: { ladder: Ladder }) {
  const days = Math.max(0, Math.ceil((new Date(ladder.season.endsAtUtc).getTime() - Date.now()) / 86_400_000));
  return (
    <div className="season__when">
      <h2>{seasonName(ladder.season.id)}赛季</h2>
      <span>还剩 {days} 天</span>
    </div>
  );
}

/** This season: its days left, the player's tier with how far to the next, and their ranked record this month. */
function SeasonBar({ ladder, profile }: { ladder: Ladder; profile: PlayerProfile }) {
  const { share, next } = tierProgress(profile.rating, profile.tier);
  const s = profile.season;
  return (
    <section className="season" aria-label="赛季">
      <SeasonWhen ladder={ladder} />
      <div className="season__tier">
        <span className={tierClass(profile.tier)}>{profile.tier}</span>
        <b>{profile.rating}</b>
        <span className="season__bar" role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(share * 100)}>
          <i style={{ width: `${share * 100}%` }} />
        </span>
        <span className="season__next">{next}</span>
      </div>
      <div className="season__record">
        <b className="records__win">{s.wins}</b> 胜 <b className="records__loss">{s.losses}</b> 负
        {profile.rank != null && <span>第 {profile.rank} 名</span>}
      </div>
    </section>
  );
}

const FIRST_STEPS_KEY = "riftbound.web.firstStepsDone";
const FIRST_STEPS_ART = "UNL-231/219";

function firstStepsDone() {
  try {
    return localStorage.getItem(FIRST_STEPS_KEY) === "1";
  } catch {
    return false;
  }
}

/**
 * For a player with fewer than three finished matches: one game against the easy computer, with the table tour
 * shown again from its start. It goes away by itself after three matches, or when dismissed.
 */
function FirstSteps({ disabled, onDismiss }: { disabled: boolean; onDismiss: () => void }) {
  const [starting, setStarting] = useState(false);
  const dismiss = () => {
    onDismiss();
    try {
      localStorage.setItem(FIRST_STEPS_KEY, "1");
    } catch {
      /* gone for this visit */
    }
  };
  const art = cardInfo(FIRST_STEPS_ART)?.image;
  return (
    <section className="firststeps">
      {art && <img className="firststeps__art" src={smallArt(art)} alt="" draggable={false} />}
      <div className="firststeps__text">
        <h2>第一次玩符文战场？</h2>
        <p>先和简单难度的电脑打一局，桌上会逐个介绍每个区域怎么用。</p>
      </div>
      <button
        className="btn"
        disabled={disabled || starting}
        onClick={() => {
          setStarting(true);
          resetGuide();
          void startPractice("easy", "random", "STANDARD").finally(() => setStarting(false));
        }}
      >
        {starting ? "正在准备…" : "开始新手对局"}
      </button>
      <button className="btn btn--ghost" onClick={dismiss}>
        不用了
      </button>
    </section>
  );
}

export function SetupScreen({ state, snapshot, prompt }: { state: ClientState; snapshot: Snapshot | null; prompt: Prompt | null }) {
  const { all, loaded } = useAllDecks(state.server);
  // The deck a room was registered with survives a reload, so a sideboard room can still swap from the same pool.
  // A new room starts with the deck chosen in the lobby.
  const deckKey = `riftbound.web.roomDeck.${state.roomId}`;
  const [deckId, setDeckId] = useState<string>(() => {
    try {
      return sessionStorage.getItem(deckKey) ?? chosenDeckId();
    } catch {
      return chosenDeckId();
    }
  });
  const [editing, setEditing] = useState<CustomDeck | null>(null);
  const [importing, setImporting] = useState(false);
  // Once the list is in, a deck that is gone falls back to the first preconstructed one.
  useEffect(() => {
    if (loaded && !all.some((d) => d.id === deckId)) setDeckId(all.find((d) => !("custom" in d))?.id ?? "");
  }, [loaded, all, deckId]);
  // A deck picked here is also the lobby's choice next time.
  const pick = (id: string) => {
    setDeckId(id);
    rememberDeck(id);
  };

  const me = snapshot?.players[state.handle];
  const opponent = snapshot ? Object.values(snapshot.players).find((p) => p.id !== state.handle) : undefined;
  const practice = usePractice();
  const canSubmit = Boolean(enabledCandidate(prompt, "SUBMIT_DECK"));
  const canReady = Boolean(enabledCandidate(prompt, "READY"));
  const canUnready = Boolean(enabledCandidate(prompt, "UNREADY"));
  const deck = all.find((d) => d.id === deckId);
  // A quick or ranked room is seated with the deck queued in the lobby (#1096); it cannot change, only ready.
  const queued = snapshot?.queuedDeck ?? null;
  // Fetch the deck's art while the player is still in setup, so the table opens fully drawn.
  const playing = queued ?? deck;
  useEffect(() => {
    if (playing) preloadArt([playing.legendCardNo, playing.championCardNo, ...playing.battlefields, ...playing.mainDeck, ...playing.runeDeck]);
  }, [playing]);
  // Best-of-three (tournament 401.3): one deck is registered for the match; between games only the play order,
  // this game's battlefield and, after a decided game, sideboard swaps change.
  const series = snapshot?.series ?? null;
  const bestOf = snapshot?.bestOf ?? series?.bestOf ?? 1;
  const sideboarded = takesSideboard(snapshot?.openingRule, bestOf);
  const setup = snapshot?.openingSetup;
  const sideProblem = sideboarded && deck ? sideboardDeckProblem(deck) : null;
  const deckIssues = [...(deck && "custom" in deck ? deckProblems(deck) : []), ...(sideProblem ? [sideProblem] : [])];
  // Until READY the server takes another deck (#742): a different pick reads "改用此卡组" and must be sent before readying.
  const submitted = Boolean(me?.deckSubmitted);
  const split = deck && sideboarded ? sideboardSplit(deck) : null;
  const changed = !queued && (!submitted || !deck || !sameAsSubmitted(state.roomId, state.handle, { ...deck, mainDeck: split?.mainDeck ?? deck.mainDeck }));
  const tags = [openingTag(snapshot?.openingRule), bestOf > 1 ? "三局两胜" : null].filter(Boolean).join(" · ");
  // The server's copy of the registered deck wins (sideboard rooms send it); otherwise the deck this browser sent.
  const registered: PreconstructedDeck | null = queued
    ? { id: `${state.roomId}:queued`, name: "", description: "", ...queued, additionalLegendCardNos: queued.additionalLegendCardNos ?? undefined, sideboard: queued.sideboard ?? [] }
    : setup?.ownDeck
      ? { id: `${state.roomId}:registered`, name: "", description: "", ...setup.ownDeck, additionalLegendCardNos: setup.ownDeck.additionalLegendCardNos ?? undefined, sideboard: setup.sideboard ?? [] }
      : submitted && deck && !changed ? deck : null;
  // The queued deck goes by its name in this browser when one of its decks has the same cards.
  const queuedName = queued && all.find((d) => d.legendCardNo === queued.legendCardNo && sameCards(d, queued))?.name;
  const choosingField = bestOf > 1 && series?.phase === "submitting_decks" && submitted && setup?.stage !== "SIDEBOARD";

  // The server's word on a deck stays beside its button until that deck changes or goes through: the automatic
  // submit is quiet, and the room's log is not on this page (P1-09).
  const [refusal, setRefusal] = useState<{ deck: string; text: string } | null>(null);
  const refused = deck && refusal?.deck === deckSignature(deck) && changed ? refusal.text : null;
  const submitDeck = async (quiet = false) => {
    if (!deck) return null;
    const signature = deckSignature(deck);
    try {
      sessionStorage.setItem(deckKey, deck.id);
    } catch {
      /* without storage a reload falls back to the first deck */
    }
    const split = sideboarded ? sideboardSplit(deck) : null;
    const receipt = await client.submit(
      {
        cmdType: "SUBMIT_DECK",
        legendCardNo: deck.legendCardNo,
        championCardNo: deck.championCardNo,
        mainDeck: split?.mainDeck ?? deck.mainDeck,
        ...(split ? { sideboard: split.sideboard } : {}),
        runeDeck: deck.runeDeck,
        battlefields: deck.battlefields,
        ...(deck.additionalLegendCardNos?.length ? { additionalLegendCardNos: deck.additionalLegendCardNos } : {}),
      },
      undefined,
      true,
    );
    if (receipt?.accepted) setRefusal(null);
    // A lost race with the other seat is not the deck's fault; the automatic submit tries again on the next prompt.
    else if (receipt && !(quiet && receipt.errorCode === "PROMPT_EXPIRED"))
      setRefusal({ deck: signature, text: readableError(receipt.errorCode ?? undefined, receipt.message ?? undefined) });
    else if (!receipt && !quiet) setRefusal({ deck: signature, text: "提交没有送达，请重试。" });
    return receipt;
  };

  // The deck chosen in the lobby goes in as soon as the room opens. A quick match or a practice game also readies
  // with it, since pressing start there already said so; a room joined by code waits for its button. Both seats
  // enter at once, so a submit can lose the race to the other seat's (the prompt moves on): it goes again, quietly,
  // on the next prompt. Once through, changing deck or readiness goes through the buttons as before.
  const auto = useRef({ room: "", submitTried: "", readyTried: "", submitted: false, readied: false });
  if (auto.current.room !== state.roomId) auto.current = { room: state.roomId, submitTried: "", readyTried: "", submitted: false, readied: false };
  const promptId = prompt?.promptId ?? "";
  const firstPick = series?.phase !== "choosing_play_order" && !choosingField && !(sideboarded && setup?.stage === "SIDEBOARD") && (series?.gameNumber ?? 1) === 1;
  useEffect(() => {
    const a = auto.current;
    if (a.submitted || a.submitTried === promptId || !firstPick || !canSubmit || submitted || !deck || deckIssues.length > 0 || state.pending) return;
    a.submitTried = promptId;
    void submitDeck(true).then((r) => {
      if (r?.accepted) a.submitted = true;
    });
  });
  const readiesItself = practice?.roomId === state.roomId || isQuickRoom(state.roomId);
  useEffect(() => {
    const a = auto.current;
    if (!readiesItself || a.readied || a.readyTried === promptId || !canReady || changed || me?.ready || state.pending) return;
    a.readyTried = promptId;
    void client.submit({ cmdType: "READY" }, undefined, true).then((r) => {
      if (r?.accepted) a.readied = true;
    });
  });

  if (editing)
    return (
      <DeckBuilder
        initial={editing}
        onClose={() => setEditing(null)}
        onUse={() => {
          pick(editing.id);
          setEditing(null);
        }}
      />
    );

  return (
    <main className="gate gate--setup">
      <header className="setup__head">
        <div>
          <RoomCode code={state.roomId} className="setup__code" />
          {tags && (
            <span className="setup__rule" title={isCityRule(snapshot?.openingRule) ? OPENING_HINT[snapshot!.openingRule as OpeningRule] : undefined}>
              {tags}
            </span>
          )}
        </div>
        {series && bestOf > 1 && <SeriesScore series={series} meId={state.handle} />}
        <div className="setup__seats">
          <Seat handle={state.handle} deck={me?.deckSubmitted} ready={me?.ready} self />
          <span className="setup__vs">对</span>
          <Seat
            name={opponent && practice?.roomId === state.roomId ? `电脑 · ${LEVEL_LABEL[practice.level]}` : undefined}
            handle={opponent?.id}
            deck={opponent?.deckSubmitted}
            ready={opponent?.ready}
          />
        </div>
        <button className="btn btn--ghost" onClick={() => client.leaveRoom()}>
          返回大厅
        </button>
      </header>

      {series?.phase === "choosing_play_order" ? (
        <PlayOrder series={series} meId={state.handle} prompt={prompt} pending={state.pending} drawn={false} summaries={snapshot?.gameSummaries} />
      ) : choosingField ? (
        <section className="setup__body">
          <SeriesBattlefield
            series={series!}
            meId={state.handle}
            prompt={prompt}
            pending={state.pending}
            ready={!!me?.ready}
            deckFields={registered?.battlefields}
            selected={setup?.ownBattlefieldCardNo}
          />
          {registered && <DeckPreview deck={registered} />}
        </section>
      ) : sideboarded && setup?.stage === "SIDEBOARD" && (registered ?? deck) ? (
        <CitySetup
          deck={(registered ?? deck)!}
          setup={setup}
          me={state.handle}
          rule={snapshot!.openingRule as OpeningRule}
          ready={!!me?.ready}
          canSubmit={canSubmit}
          canReady={canReady}
          canUnready={canUnready}
          pending={state.pending}
        />
      ) : queued ? (
        <section className="setup__body">
          <div className="setup__pick">
            <h2>{queuedName || "入队时的卡组"}</h2>
            <div className="setup__actions">
              {canReady && (
                <button className="btn btn--primary" disabled={state.pending} onClick={() => void client.submit({ cmdType: "READY" })}>
                  准备开战
                </button>
              )}
              {canUnready && (
                <button className="btn btn--ghost" disabled={state.pending} onClick={() => void client.submit({ cmdType: "UNREADY" })}>
                  取消准备
                </button>
              )}
              {!canReady && !canUnready && <p className="muted">{prompt?.reason ?? "等待服务器…"}</p>}
            </div>
          </div>
          <DeckPreview deck={registered!} />
        </section>
      ) : (
      <section className="setup__body">
        <div className="setup__pick">
        <h2>{me?.deckSubmitted ? "卡组已提交" : "选择卡组"}</h2>
        <DeckGrid decks={all} selected={deckId} disabled={!canSubmit} onPick={pick} />
        <div className="setup__actions">
          {canSubmit && changed && (
            <button className="btn btn--primary" disabled={!deck || state.pending || deckIssues.length > 0} onClick={() => void submitDeck()}>
              {submitted ? "改用此卡组" : "使用此卡组"}
            </button>
          )}
          {canSubmit && deck && (
            <button className="btn btn--ghost" onClick={() => setEditing("custom" in deck ? (deck as CustomDeck) : newDeckFrom(deck))}>
              {"custom" in deck ? "编辑卡组" : "复制并编辑"}
            </button>
          )}
          {canSubmit && (
            <button className="btn btn--ghost" onClick={() => setEditing(newDeckFrom())}>
              新建卡组
            </button>
          )}
          {canSubmit && (
            <button className="btn btn--ghost" aria-expanded={importing} onClick={() => setImporting(!importing)}>
              导入卡组
            </button>
          )}
          {deckIssues.length > 0 ? (
            <p className="warn small">这套卡组还不完整：{deckIssues[0]}</p>
          ) : (
            refused && (
              <p className="warn small" role="alert">
                {refused}
              </p>
            )
          )}
          {canReady && !changed && (
            <button className="btn btn--primary" disabled={state.pending} onClick={() => void client.submit({ cmdType: "READY" })}>
              准备开战
            </button>
          )}
          {canUnready && (
            <button className="btn btn--ghost" disabled={state.pending} onClick={() => void client.submit({ cmdType: "UNREADY" })}>
              取消准备
            </button>
          )}
          {!canSubmit && !canReady && <p className="muted">{prompt?.reason ?? "等待服务器…"}</p>}
        </div>
        {importing && (
          <ImportDeck
            onCancel={() => setImporting(false)}
            onImported={(d) => {
              setImporting(false);
              setEditing(d);
            }}
          />
        )}
        </div>
        {deck && <DeckPreview deck={deck} />}
      </section>
      )}
    </main>
  );
}

/** A seat at the table before play: `name` stands in for a player without an account (the computer). */
export function Seat({ name, handle, deck, ready, self }: { name?: string; handle?: string; deck?: boolean; ready?: boolean; self?: boolean }) {
  const taken = Boolean(name || handle);
  return (
    <div className={`seat${self ? " seat--self" : " seat--opp"}`}>
      <span className="seat__name">{name ?? (handle ? <Name handle={handle} /> : "等待对手加入")}</span>
      <span className="seat__state">{!taken ? "空位" : ready ? "已准备" : deck ? "已选卡组" : "选卡组中"}</span>
    </div>
  );
}

/** Practice against the computer: it joins a fresh room with a preconstructed deck. */
function PracticeTray({ server, disabled, hidden, why }: { server: string; disabled: boolean; hidden: boolean; why: string | null }) {
  const [level, setLevel] = useState<Level>("normal");
  const [deckId, setDeckId] = useState("random");
  const decks = usePreconstructed(server, true);
  const [starting, setStarting] = useState(false);
  const [rule, setRule] = useState<OpeningRule>("STANDARD");
  return (
    <div id="tray-practice" role="tabpanel" aria-labelledby="mode-practice" className="tray__panel" hidden={hidden}>
      <Seg label="难度" value={level} options={(Object.keys(LEVEL_LABEL) as Level[]).map((l) => [l, LEVEL_LABEL[l], LEVEL_HINT[l]] as const)} onChange={setLevel} />
      <select className="input tray__select" value={deckId} onChange={(e) => setDeckId(e.target.value)} aria-label="电脑卡组">
        <option value="random">电脑随机卡组</option>
        {decks.map((d) => (
          <option key={d.id} value={d.id}>
            {d.name}
          </option>
        ))}
      </select>
      <RulePicker value={rule} onChange={setRule} />
      <Why text={why} />
      <button
        className="btn btn--primary tray__go"
        disabled={disabled || starting}
        onClick={() => {
          setStarting(true);
          void startPractice(level, deckId, rule).finally(() => setStarting(false));
        }}
      >
        {starting ? "正在准备…" : "开始练习"}
      </button>
    </div>
  );
}

/** Where this player stands with another: undefined on a server without friends. */
function friendship(state: ClientState, handle: string): Friendship | undefined {
  if (!state.friends) return undefined;
  if (state.friends.some((f) => f.handle === handle)) return "friend";
  if (state.friendRequests.incoming.includes(handle)) return "asking";
  if (state.friendRequests.outgoing.includes(handle)) return "asked";
  return "none";
}
