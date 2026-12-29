import { useCallback, useEffect, useMemo, useRef, useState, type CSSProperties, type MouseEvent, type PointerEvent as ReactPointerEvent } from "react";
import { AnimatePresence, LayoutGroup } from "motion/react";
import { client, readableError, type ClientState } from "../net/client";
import {
  buildCommand,
  choiceObjectIds,
  effectPlays,
  enabledCandidate,
  initialSelection,
  isRecycle,
  isTap,
  joinMoves,
  moveFee,
  namesCost,
  objectActions,
  onOffer,
  recyclesByLoss,
  tapBeforeRecycle,
  type ActionStep,
  type ObjectAction,
  type Selection,
} from "../game/actions";
import { effectChoiceNote, effectPlayFor, effectPlayNote, playSkip, withoutPlay } from "../game/effectPlay";
import { choiceCardNo } from "../game/cards";
import { matchPoint } from "../game/changes";
import { conquestOutcome } from "../game/conquest";
import { preloadArt } from "../game/art";
import { cue } from "../game/sound";
import type { Choice, GameObject, PlayCostQuote, Prompt, Snapshot, TableBattlefield } from "../game/types";
import { Ambient } from "./Ambient";
import { Card, CardZoom, HoverPreview, onScreen, previewAnchor, type CardMark, type HoverHandler } from "./Card";
import { handTilt } from "./Foil";
import { GearTag } from "./GearTag";
import { ChainArrows, Dock, EventFx, RevealShow, RewindFx, Spotlight } from "./Overlay";
import { Flights, LastPlayed, Stage } from "./Stage";
import { GpuFx } from "./fx/GpuFx";
import { Danmaku } from "./Danmaku";
import { useDisplayName } from "./Name";
import { Rail } from "./Rail";
import { Battlefield, HeroActsRow, OpponentHand, ScoreSpine, Side, type RenderObject, type ZoneView } from "./Zones";
import { RankedWarning } from "./table/Clock";
import { ActionMenu } from "./table/ActionMenu";
import { dropIdsAt, playsAt, useCardDrag, type Drag } from "./table/drag";
import {
  hoverNow,
  touchPointer,
  useActsInHandRow,
  useAutoPass,
  useAutoPassPreference,
  useStopAtEveryWindow,
  useCardNameHover,
  useCardZoom,
  useSecondPress,
  useEndTurnCheckPreference,
  useHoverAutoClear,
  useOpponentArrivals,
  usePointedLink,
  useResultSounds,
  useTableHotkeys,
  useHandFit,
  useTurnBanner,
  useViewportFit,
  type Hover,
} from "./table/hooks";
import { duplicateBadges, useCardChoice } from "./table/cardChoice";
import { MulliganPanel } from "./table/MulliganPanel";
import { OpeningReveal, useOpening } from "./table/OpeningReveal";
import {
  aheadStep,
  applyChoice,
  carryPick,
  chooseLegend,
  chosenFor,
  chosenLegend,
  chosenTargets,
  droppedChoice,
  GROUP,
  legendReady,
  legendRuneChoices,
  needsConfirm,
  offeredCosts,
  placeFiltered,
  plainPlay,
  priced,
  quoteStale,
  refusesCost,
  rewind,
  skipDeadTargets,
  skipped,
  targetOptions,
  targetTaken,
  toggleCost,
  toggleLegendRune,
  withCosts,
  withoutDoubtful,
  withPowerCut,
  withQuote,
  type Pick,
} from "./table/pick";
import { PickBar } from "./table/PickBar";
import { usePlayBlock } from "./table/playBlock";
import { ResultPanel } from "./table/ResultPanel";
import { endReason, gameOver } from "../game/endReason";
import { RuneBar } from "./table/RuneBar";
import { RemakePanel, useRemake } from "./table/Remake";
import { SendingNote } from "./table/SendingNote";
import { TurnBanner } from "./table/TurnBanner";
import { ZoneViewer } from "./table/ZoneViewer";
import { DeckViewer } from "./table/DeckViewer";
import { useShortcutLayer } from "./table/shortcuts";
import { ChainChip, ChainViewer } from "./table/ChainViewer";
import { PlayHistory } from "./table/PlayHistory";
import { TablePings } from "./table/Pings";
import { loadMatchDeck } from "../game/matchDeck";
import { usePractice } from "../ai/practice";
import { useAwayAlert } from "./table/awayAlert";
import { quantityChoice } from "../game/quantity";
import { chainOrder } from "../game/chainOrder";
import { answersOnTable, askedOnTable, namedCards } from "../game/ruleChoice";

/** Zones whose cards lie face up on the board (piles such as the trash open in a viewer instead). */
const ON_TABLE = new Set(["BASE", "BATTLEFIELD", "HAND", "LEGEND", "CHAMPION"]);

/** The pick with the server's quote and the runes it taps besides, or with its reason for turning the play down. */
const quotedPick = (pick: Pick, { quote, added }: { quote: PlayCostQuote | null; added: string[] }): Pick => ({
  ...withQuote(pick, quote, quote && !quote.canPay ? readableError(quote.errorCode, quote.message) : undefined),
  addedTaps: added,
});

/** What the server says a play costs, with the runes to tap for its mana. A refusal is priced as the play it turns down, and taps none. */
const quoteOf = (pick: Pick) => {
  const cmd = buildCommand(pick.action, pick.sel);
  return refusesCost(pick) ? client.quotePlayWithTaps({ ...cmd, cmdType: "PLAY_CARD" }, []) : client.quotePlayWithTaps(cmd, pick.action.taps);
};

export function Table({ state, snapshot, prompt }: { state: ClientState; snapshot: Snapshot; prompt: Prompt | null }) {
  const meId = state.handle;
  const me = snapshot.players[meId];
  const opp = Object.values(snapshot.players).find((p) => p.id !== meId);
  const objects = useMemo(() => {
    const all: Record<string, GameObject> = {};
    for (const p of Object.values(snapshot.players)) Object.assign(all, p.objects);
    return all;
  }, [snapshot]);

  // Everything visible (including the opponent's revealed cards) is fetched ahead of its first hover.
  useEffect(() => preloadArt(Object.values(objects).map((o) => o.cardNo)), [objects]);

  const skip = playSkip(prompt);
  const actions = useMemo(() => onOffer(joinMoves(objectActions(prompt, objects)), Boolean(skip)), [prompt, objects, skip]);
  const promptType = prompt?.view?.type ?? "WAIT";
  const [menuFor, setMenuFor] = useState<string | null>(null);
  const [pick, setPick] = useState<Pick | null>(null);
  /** A confirmed play is out to be priced once more: nothing else is taken up until it is sent, or back in the bar. */
  const [sending, setSending] = useState(false);
  const busy = state.pending || sending;
  const [mulligan, setMulligan] = useState<string[]>([]);
  const [opened, setHover] = useState<Hover>(null);
  const hover = hoverNow(opened, objects);
  const [zoneView, setZoneView] = useState<ZoneView>(null);
  const [deckOpen, setDeckOpen] = useState(false);
  const [chainOpen, setChainOpen] = useState(false);
  const toggleChain = useCallback(() => setChainOpen((o) => !o), []);
  const closeChain = useCallback(() => setChainOpen(false), []);
  const [historyOf, setHistoryOf] = useState<"opp" | "me" | null>(null);
  const closeHistory = useCallback(() => setHistoryOf(null), []);
  // Read when the deck pile is opened too: a series game registers its deck again before play.
  const gameNumber = snapshot.series?.gameNumber;
  const matchDeck = useMemo(() => loadMatchDeck(state.roomId, meId, gameNumber), [state.roomId, meId, gameNumber, deckOpen]); // eslint-disable-line react-hooks/exhaustive-deps
  const [runeSel, setRuneSel] = useState<string[]>([]);
  // The page passes for the player only while 自动让过 is on in the settings and 手动让过 is off for this match.
  const autoPassPreferred = useAutoPassPreference();
  const stopEveryWindow = useStopAtEveryWindow(prompt);
  const autoPass = autoPassPreferred && !stopEveryWindow;
  const endTurnCheck = useEndTurnCheckPreference();
  const recent = useOpponentArrivals(snapshot, meId);

  // Drops act through the latest handlers: auto-pay quotes and prompts change after the drag starts.
  const { drag, dragRef, suppressClick, begin: beginCardDrag, cancel: cancelDrag } = useCardDrag(
    (d, ids, x, y) => {
      if (d.kind === "hand") {
        if (playsAt(x, y)) void playCard(d.id, ids);
      } else if (ids.some((i) => i === "BASE" || i.startsWith("BATTLEFIELD:"))) {
        moveUnitsTo([d.id], ids);
      }
    },
    () => setHover(null),
  );

  // A number asked midway through an effect is answered in the decision box; the unit it is for stays marked.
  const quantity = useMemo(() => quantityChoice(prompt), [prompt]);
  // A choice the server asks midway through an action (where Yasuo's unit goes, which unit moves) names
  // things on the table: they light up and answer it when clicked, like a pick, unless several answers name the same one.
  // Choosing again for a spell taken over is such a pick too, one change after another.
  const remake = useRemake(prompt, snapshot);
  const ruleChoice = useMemo(() => {
    const cand = enabledCandidate(prompt, "PAY_COST");
    const md = cand?.metadata;
    const first = cand?.selectionSteps?.[0];
    if (!cand || !md || md.paymentWindow !== "RULE_REPLACEMENT" || !first || md.cost?.mana || md.cost?.power || quantity) return null;
    return { md, choices: first.choices, map: remake ? new Map([...remake.ways.keys()].map((id) => [id, id])) : answersOnTable(first.choices, objects) };
  }, [prompt, quantity, objects, remake]);
  // A card choice (the decision box's cards) is answered on the board too: its cards light up and toggle on click.
  const cardChoice = useCardChoice(prompt, objects);
  const link = usePointedLink();
  const answerRule = (choiceId: string) =>
    remake ? remake.click(choiceId) : void client.submit({ cmdType: "PAY_COST", paymentId: ruleChoice!.md.paymentId, paymentWindow: ruleChoice!.md.paymentWindow, paymentChoiceIds: [choiceId] });
  // What the last submitted action chose stays marked while the server asks the rest of it.
  const [committed, setCommitted] = useState<string[]>([]);

  // Any new prompt invalidates half-built selections, except one that offers the same action again while a
  // rewind is asked for, refused or withdrawn: nothing happened in the game, so the choices so far stay (AUD-046).
  const hadRewind = useRef(false);
  useEffect(() => {
    const negotiating = hadRewind.current || Boolean(snapshot?.rewindRequest);
    hadRewind.current = Boolean(snapshot?.rewindRequest);
    setMenuFor(null);
    setPick((cur) => (negotiating ? carryPick(cur, actions) : null));
    setRuneSel([]);
    if (!ruleChoice) setCommitted([]);
  }, [prompt?.promptId]); // eslint-disable-line react-hooks/exhaustive-deps

  // A quote holds for the costs it was asked about. After the player changes them (another rune, an extra cost
  // dropped), ask again, so the bar never blocks a payment that would go through (AUD-005). A play with targets is asked
  // about as soon as they are chosen, an echo's too. A rune that quote leaves in doubt is then tried without: one that is
  // not missed goes back on the table.
  const quoting = useRef(0);
  useEffect(() => {
    // With a step open, or a legend still short of its runes, there is no price yet, and the play is held back by itself.
    if (!pick || pick.action.steps[pick.step] || !legendReady(pick)) return;
    const stale = quoteStale(pick);
    const asked = stale ? pick : withoutDoubtful(pick);
    if (!asked) return;
    const n = ++quoting.current;
    void quoteOf(asked).then((answer) => {
      if (n !== quoting.current) return;
      setPick((cur) => {
        if (!cur || cur.action !== pick.action || cur.sel !== pick.sel) return cur;
        return stale || answer.quote?.canPay ? quotedPick({ ...cur, sel: asked.sel }, answer) : { ...cur, doubtful: cur.doubtful?.slice(1) };
      });
    });
  }, [pick]);

  useEffect(() => {
    if (promptType !== "MULLIGAN") setMulligan([]);
  }, [promptType]);

  // The mulligan panel stays up until both players are done, plus the time the last exchange takes
  // to play out. `swap` is the player's sent swap: `out` the cards set aside, `hand` the hand before,
  // `at` when the new cards arrived.
  const inMulligan = snapshot.timing.phase === "MULLIGAN";
  const [swap, setSwap] = useState<{ out: string[]; hand: string[]; at?: number } | null>(null);
  // The server keeps the kept cards first and appends the draws (a first-turn draw may follow them).
  const drawn = swap ? me.zones.hand.filter((id) => !swap.hand.includes(id)).slice(0, swap.out.length) : [];
  // Each draw takes the slot of a card it replaced, so the hand does not reshuffle in front of the player.
  const mulliganHand = (() => {
    if (!swap || !drawn.length) return me.zones.hand;
    let k = 0;
    return swap.hand.flatMap((id) => (swap.out.includes(id) ? (k < drawn.length ? [drawn[k++]] : []) : [id]));
  })();
  useEffect(() => {
    if (swap && drawn.length && !swap.at) setSwap({ ...swap, at: Date.now() });
  }, [swap, drawn.length]);
  useEffect(() => {
    if (!swap || inMulligan) return;
    const t = setTimeout(() => setSwap(null), swap.at ? Math.max(0, swap.at + 2400 + drawn.length * 160 - Date.now()) : 600);
    return () => clearTimeout(t);
  }, [swap, inMulligan, drawn.length]);
  const submitMulligan = () => {
    const out = mulligan;
    if (out.length) setSwap({ out, hand: me.zones.hand });
    void client.submit({ cmdType: "MULLIGAN", handObjectIds: out }).then((r) => {
      if (!r?.accepted) setSwap(null);
    });
  };

  // The opponent's exchange: only how many and which slots are public. `oppGen` counts the swaps per
  // slot so a swapped back is replaced by a new one; `oppSwapping` holds the panel while it plays.
  const [oppGen, setOppGen] = useState<Record<number, number>>({});
  const [oppSwapping, setOppSwapping] = useState(false);
  const seenBatch = useRef(state.eventBatches.at(-1)?.seq ?? 0);
  useEffect(() => {
    const fresh = state.eventBatches.filter((b) => b.seq > seenBatch.current);
    if (!fresh.length) return;
    seenBatch.current = fresh[fresh.length - 1].seq;
    for (const e of fresh.flatMap((b) => b.events)) {
      if (e.kind === "MATCH_REWOUND") {
        // An accepted rewind brings back an earlier board. A swap still showing from before it would keep the
        // mulligan panel waiting on an exchange that no longer happened, so both seats start that choice afresh.
        setSwap(null);
        setMulligan([]);
        setOppGen({});
        setOppSwapping(false);
        continue;
      }
      const p = e.payload ?? {};
      // The table goes back to before the assembly or the play, which on its own looks like nothing was done.
      if ((e.kind === "ASSEMBLY_CANCELLED" || e.kind === "AMBUSH_CANCELLED") && p.playerId === meId) client.toast(e.description, "info");
      const count = Number(p.setAsideCount) || 0;
      if (e.kind !== "MULLIGAN_COMPLETED" || p.playerId === meId || !count) continue;
      const size = opp?.zones.handHidden ?? count;
      // Older servers send only the count; then the rightmost backs stand in for the swapped ones.
      const slots = Array.isArray(p.setAsidePositions) ? (p.setAsidePositions as unknown[]).map(Number) : Array.from({ length: count }, (_, i) => size - count + i);
      setOppGen((g) => {
        const next = { ...g };
        for (const i of slots) next[i] = (next[i] ?? 0) + 1;
        return next;
      });
      setOppSwapping(true);
    }
  }, [state.eventBatches]); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => {
    if (!oppSwapping) return;
    const t = setTimeout(() => setOppSwapping(false), 1900);
    return () => clearTimeout(t);
  }, [oppSwapping, oppGen]);
  const over = gameOver(snapshot);
  // A game conceded during the mulligan ends in that phase; its board is looked at without the panel.
  const showMulligan = !over && (inMulligan || Boolean(swap) || oppSwapping);
  const banner = useTurnBanner(snapshot, meId, showMulligan);


  useViewportFit();
  useShortcutLayer(!!menuFor, () => setMenuFor(null));
  useShortcutLayer(!!zoneView, () => setZoneView(null));
  useShortcutLayer(deckOpen && !!matchDeck, () => setDeckOpen(false));
  useTableHotkeys(() => {
    setPick(null);
    setRuneSel([]);
    endTurn.disarm();
    skipPlay.disarm();
  });

  // ---------- resources ----------
  const tapIds = useMemo(() => new Set((enabledCandidate(prompt, "TAP_RUNE")?.sources ?? []).map((s) => s.id)), [prompt]);
  const recycleIds = useMemo(() => new Set((enabledCandidate(prompt, "RECYCLE_RUNE")?.sources ?? []).map((s) => s.id)), [prompt]);
  const isRune = (id: string) => me.zones.baseRunes.includes(id);

  // Mana a play would tap runes for; the server already offers every play tapping can afford.
  const autoTapOf = (id: string): number | null => {
    const plays = actions.get(id)?.filter((a) => a.cmdType === "PLAY_CARD") ?? [];
    return plays.length && plays.every((a) => a.manaShortfall > 0) ? Math.min(...plays.map((a) => a.manaShortfall)) : null;
  };

  // Auto-pass: in a priority or focus window where this player has nothing at all to respond with,
  // pass after a short beat. Any playable card or ability stops it.
  // An effect that waits for a play is theirs to answer, also where nothing can be played.
  const effectPlay = effectPlayFor(snapshot, meId);
  const effectAsks = effectPlay ?? effectPlayFor(snapshot, meId, "CHOOSE_CARDS");
  const respondable = Boolean(effectPlay) || [...actions.values()].flat().some((a) => a.cmdType !== "TAP_RUNE" && a.cmdType !== "RECYCLE_RUNE");
  const passRefused = useAutoPass(autoPass, snapshot, prompt, respondable, Boolean(pick || menuFor || busy));
  const autoAnswered = (promptType === "STACK_PRIORITY" || promptType === "SPELL_DUEL_FOCUS") && autoPass && !respondable && !passRefused;
  // A response window the player must answer: the table edge and the pass button breathe, and a soft
  // chime sounds as it opens. Windows auto-pass will answer stay quiet.
  const awaitingResponse =
    Boolean(prompt?.actionable) && (promptType === "STACK_PRIORITY" || promptType === "SPELL_DUEL_FOCUS") && !autoAnswered;
  const wasAwaiting = useRef(false);
  useEffect(() => {
    if (awaitingResponse && !wasAwaiting.current) cue("respond");
    wasAwaiting.current = awaitingResponse;
  }, [awaitingResponse]);
  // Anything that waits on the player, except windows auto-pass answers, calls them back when they are away.
  useAwayAlert(Boolean(prompt?.actionable) && !autoAnswered);

  // What the turn could still use, read only from the server's offer: cards it lets the player play, and
  // units in base it lets move out. Abilities and the rest are optional too often to count; units already
  // on a battlefield usually stay on purpose. Ending the turn with any of it left asks twice.
  const myMainTurn = promptType === "MAIN_ACTION" && (snapshot.timing.turnPlayerId || snapshot.activePlayerId) === meId;
  const leftover = useMemo(
    () =>
      endTurnCheck && myMainTurn
        ? [...actions]
            .filter(([id, list]) => list.some((a) => a.cmdType === "PLAY_CARD" || (a.cmdType === "MOVE_UNIT" && me.zones.base.includes(id))))
            .map(([id]) => id)
        : [],
    [endTurnCheck, myMainTurn, actions, me.zones.base],
  );
  const moment = `${prompt?.promptId}|${busy}|${Boolean(pick)}`;
  const endTurn = useSecondPress(leftover.length > 0, moment, () => void client.submit({ cmdType: "END_TURN" }));

  const runRuneCommand = async (cmdType: "TAP_RUNE" | "RECYCLE_RUNE", ids: string[]) => {
    if (!ids.length) return null;
    return client.submit({ cmdType, sourceObjectId: ids[0], sourceObjectIds: ids.slice(0, 12) });
  };

  const tapFirst = (action: ObjectAction, sel: Selection) => tapBeforeRecycle(action, sel, (id) => tapIds.has(id) && !objects[id]?.isExhausted);
  /** The payment as it goes to the server: with the runes the quote added, those recycled while ready tapped first. */
  const asPaid = ({ action, sel, addedTaps = [] }: Pick) => tapFirst(action, { ...sel, optionalCosts: [...addedTaps, ...sel.optionalCosts] });

  // ---------- picking ----------
  const currentStep: ActionStep | undefined = pick ? pick.action.steps[pick.step] : undefined;
  const moveOf = (id: string) => actions.get(id)?.find((a) => a.cmdType === "MOVE_UNIT");
  const grouping = pick?.action.cmdType === "MOVE_UNIT" && currentStep?.role === "destination";
  const destinationsOf = (id: string): string[] => (moveOf(id)?.requirement?.destinationChoices ?? []).map((d: { id: string }) => d.id);
  // A target step offers only cards that keep the targets on the way to a legal combination (#734).
  const targets = pick ? targetOptions(pick, currentStep) : null;
  const skipAllowed = !targets || targets.canSkip;
  // An echo's step goes by what that echo does and aims at.
  const choosing = pick && chosenFor(pick, currentStep);
  // The unit to destroy lights up along with the choice of what it brings back, so either can come first (残酷复活).
  const ahead = pick ? aheadStep(pick) : undefined;
  const stepChoices = useMemo(() => {
    let choices = targets?.choices ?? currentStep?.choices ?? [];
    // Spells that move their targets to one chosen place, or each to its own, list each target's legal destinations (#478).
    if (pick && (currentStep?.role === "move" || choosing?.action.requirement?.destinationChoicesByTargetObjectId)) return placeFiltered(pick, currentStep, choices);
    // Older prompts without per-target data: a target's own location is never a legal destination (CN 355.4).
    if (currentStep?.role === "destination" && choosing?.action.requirement?.destinationLabel === "移动目的地" && choosing.sel.targets.length) {
      const at = choosing.sel.targets.map((id) => objects[id]?.location).filter(Boolean);
      return choices.filter((c) =>
        c.id.startsWith("BATTLEFIELD:")
          ? at.every((l) => l!.battlefieldObjectId !== c.id.slice(12))
          : c.id.startsWith("BASE:")
            ? at.every((l) => l!.playerId === c.id.slice(5) && !/BASE/i.test(l!.zone))
            : true,
      );
    }
    if (!grouping || !pick?.group.length) return choices;
    return choices.filter((c) => pick.group.every((id) => destinationsOf(id).includes(c.id)));
  }, [currentStep, grouping, pick, objects]); // eslint-disable-line react-hooks/exhaustive-deps
  // Units already in the group can always leave it; others may join only if a shared destination remains.
  const peers = useMemo(() => {
    if (!grouping) return [];
    const shared = new Set(stepChoices.map((c) => c.id));
    return [...actions.keys()].filter(
      (id) => id !== pick!.action.sourceObjectId && moveOf(id) && (pick!.group.includes(id) || destinationsOf(id).some((d) => shared.has(d))),
    );
  }, [grouping, actions, pick, stepChoices]); // eslint-disable-line react-hooks/exhaustive-deps
  // Once targets are set, an optional cost that names a unit (冥想: exhaust a friendly unit to draw again)
  // lights that unit; clicking it toggles the cost, like the cost's chip in the pick bar.
  const costUnits = useMemo(() => {
    const map = new Map<string, string>();
    if (!pick || currentStep) return map;
    for (const c of [...offeredCosts(pick), ...legendRuneChoices(pick)]) for (const id of choiceObjectIds(c)) if (objects[id]) map.set(id, c.id);
    return map;
  }, [pick, currentStep, objects]);
  const legal = useMemo(() => {
    if (!pick && ruleChoice) return ruleChoice.map;
    if (costUnits.size) return costUnits;
    const map = new Map<string, string>();
    if (!pick && cardChoice && !cardChoice.confirmOne) {
      for (const c of cardChoice.choices) if (objects[c.id]) map.set(c.id, c.id);
      return map;
    }
    for (const choice of [...stepChoices, ...(ahead?.choices ?? [])]) {
      if (pick && (targetTaken(pick, choice.id) || pick.sel.optionalCosts.includes(choice.id))) continue;
      for (const id of choiceObjectIds(choice)) map.set(id, choice.id);
    }
    for (const id of peers) map.set(id, GROUP + id);
    return map;
  }, [stepChoices, ahead, peers, pick, ruleChoice, costUnits, cardChoice, objects]);
  // A hand card the prompt offers nothing for says why it cannot be played: under its preview while hovered,
  // and in a toast when clicked. Not while an action or a choice is being made, which is what the player is doing.
  const playBlock = usePlayBlock(prompt, snapshot, meId);
  const blocked = (id: string) =>
    !pick && !ruleChoice && !cardChoice && promptType !== "MULLIGAN" && me.zones.hand.includes(id) && !actions.has(id);
  const sayBlocked = (id: string) => void playBlock.explain(id).then((text) => client.toast(text, "info"));
  const hoverId = hover?.object?.objectId;
  const hoverBlocked = Boolean(hoverId && blocked(hoverId));
  useEffect(() => {
    if (hoverBlocked) void playBlock.explain(hoverId!);
  }, [hoverId, hoverBlocked, prompt?.promptId]); // eslint-disable-line react-hooks/exhaustive-deps

  // When every card on offer is out on the table, the decision box waits at the board's edge so they can be clicked there.
  const choiceOnTable = Boolean(
    cardChoice &&
      !cardChoice.confirmOne &&
      cardChoice.choices.length > 0 &&
      cardChoice.choices.every((c) => legal.has(c.id) && ON_TABLE.has(String(objects[c.id]?.location?.zone ?? ""))),
  );
  // A rule choice whose every answer can be clicked on the table (a unit to return or destroy, where a unit goes) is
  // answered there, so the decision box waits at the edge too instead of covering those cards.
  const choiceKind = snapshot.timing.pendingPayment?.choiceKind;
  const onTable = (id: string) => id === "BASE" || id.startsWith("BASE:") || ON_TABLE.has(String(objects[id]?.location?.zone ?? ""));
  const ruleOnTable = Boolean(ruleChoice && !pick && askedOnTable(ruleChoice.choices, objects, choiceKind, onTable));
  // Offered cards that look alike get a number, shown on the board and in the decision box or pick bar alike. A rule
  // choice numbers every card it is about, also where a click on the table would not say which answer is meant.
  const badges = useMemo(() => {
    if (remake) {
      // In one order throughout, so that a card keeps its number as the targets change; spells in the order the chain lists them.
      const ids = [...remake.part.targets.flatMap((t) => t.id ?? []), ...remake.part.offers.map((o) => o.id)].sort();
      const spells = chainOrder(snapshot.stack).filter((s) => ids.includes(s.stackItemId ?? ""));
      return new Map([...duplicateBadges(ids, objects), ...duplicateBadges(spells.map((s) => s.stackItemId!), Object.fromEntries(spells.map((s) => [s.stackItemId, s as unknown as GameObject])))]);
    }
    const pay = enabledCandidate(prompt, "PAY_COST");
    const asked = pay?.metadata?.paymentWindow === "RULE_REPLACEMENT" ? pay.selectionSteps?.[0]?.choices : undefined;
    return duplicateBadges(asked ? namedCards(asked, objects) : [...legal.keys()], objects);
  }, [prompt, legal, objects, remake]);

  // With two steps open at once each numbers its own cards: a unit that is alone of its kind on the table is not a
  // second one because the list of what it can bring back shows another. The gear that lends a unit skills is numbered along with them.
  const pickBadges = useMemo(() => {
    if (ahead) return new Map([stepChoices, ahead.choices].flatMap((choices) => [...duplicateBadges(choices.flatMap(choiceObjectIds), objects)]));
    const lenders = actions.get(menuFor ?? pick?.action.sourceObjectId ?? "")?.flatMap((a) => a.requirement?.copyEquipmentObjectId ?? []);
    return lenders?.length ? new Map([...badges, ...duplicateBadges(lenders, objects)]) : badges;
  }, [ahead, stepChoices, badges, objects, menuFor, pick, actions]);

  const submitPick = (p: Pick) => {
    setPick(null);
    setCommitted([p.action.sourceObjectId, ...chosenTargets(p.sel), ...p.group]);
    if (p.action.cmdType === "MOVE_UNIT" && p.group.length && p.sel.destination) {
      // A group move names its units and destination; each unit keeps its own origin.
      void client.submit(
        {
          cmdType: "MOVE_UNIT",
          sourceObjectId: p.action.sourceObjectId,
          sourceObjectIds: [p.action.sourceObjectId, ...p.group],
          destination: p.sel.destination,
        },
        p.action.promptId,
      );
      return;
    }
    if (refusesCost(p)) {
      setSending(true);
      void submitRefusal(p).finally(() => setSending(false));
      return;
    }
    if (p.action.cmdType !== "PLAY_CARD") {
      void client.submit(buildCommand(p.action, tapFirst(p.action, withOptionPayment(p))), p.action.promptId);
      return;
    }
    setSending(true);
    void submitPlay(p).finally(() => setSending(false));
  };

  /** A cost that comes to nothing cannot be refused: the choices come back, for the player to change them or leave it. */
  const submitRefusal = async (p: Pick): Promise<void> => {
    const quoted = quotedPick({ ...p, step: p.action.steps.length }, await quoteOf(p));
    if (!quoted.nothingToRefuse) {
      void client.submit(buildCommand(p.action, p.sel), p.action.promptId);
    } else if (client.state.prompt?.promptId === p.action.promptId) {
      setCommitted([]);
      setPick(quoted);
    }
  };

  /** The payment without the runes its quote leaves in doubt, as far as the play goes through without them. */
  const withoutSpare = async (p: Pick): Promise<Pick> => {
    const fewer = withoutDoubtful(p);
    if (!fewer) return p;
    const answer = await quoteOf(fewer);
    return withoutSpare(answer.quote?.canPay ? quotedPick(fewer, answer) : { ...p, doubtful: p.doubtful?.slice(1) });
  };

  /** Pays the chosen option's cost from runes in the same command when the pool is short. An assembly has its runes by now. */
  const withOptionPayment = ({ action, sel }: Pick): Selection => {
    if (namesCost(action)) return sel;
    const option = [...action.requiredCosts, ...sel.optionalCosts].find((c) => !isTap(c) && !isRecycle(c));
    const cost = action.requirement?.costsByChoice?.[option ?? ""];
    if (!cost) return sel;
    const taps = action.taps.slice(0, Math.max(0, Number(cost.mana ?? 0) - (me.runePool.mana ?? 0)));
    const recycles = recyclesByLoss(action.recycles.map((c) => c.id), action.taps).slice(0, Math.max(0, Number(cost.power ?? 0) - (me.runePool.power ?? 0)));
    return { ...sel, optionalCosts: [...sel.optionalCosts, ...taps, ...recycles] };
  };

  // Targets can add costs (e.g. spellshield), so quote the exact play before sending it.
  const submitPlay = async (p: Pick): Promise<void> => {
    const { sel } = p;
    if (plainPlay(p)) {
      void client.submit(buildCommand(p.action, sel), p.action.promptId);
      return;
    }
    // One quote: the server also adds the rune taps that cover missing mana (#694).
    const answer = await quoteOf(p);
    const { quote } = answer;
    const quoted = quotedPick({ ...p, step: p.action.steps.length }, answer);
    // Runes that turned out to be spare are let go; what is left to pay with is asked about before it is sent.
    if (quoted.sel !== sel) return submitPlay(quoted);
    if (!quote || (quote.isValid && quote.canPay)) {
      // Confirmed before the bar was through with the runes in doubt, those left are tried now.
      const open = p.doubtful && !quoteStale(p) ? p.doubtful : quoted.doubtful;
      void client.submit(buildCommand(p.action, asPaid(await withoutSpare({ ...quoted, doubtful: open }))), p.action.promptId);
      return;
    }
    // The choices come back with what is missing, for the player to change the last one or how to pay, unless the
    // table has moved on to another prompt meanwhile.
    if (client.state.prompt?.promptId !== p.action.promptId) {
      client.toast(quoted.refused ?? "费用不足，这张牌没有打出。");
      return;
    }
    setCommitted([]);
    setPick(quoted);
  };

  const advance = (next: Pick) => {
    let p = skipDeadTargets(next);
    if (p.step >= p.action.steps.length) {
      p = priced(withPowerCut(p));
      if (needsConfirm(p)) setPick(p);
      else submitPick(p);
      return;
    }
    setPick(p);
  };

  const choose = (choiceId: string) => {
    if (pick && !currentStep && legendRuneChoices(pick).some((c) => c.id === choiceId)) {
      setPick(toggleLegendRune(pick, choiceId));
      return;
    }
    if (pick && !currentStep && [...costUnits.values()].includes(choiceId)) {
      setPick(toggleCost(pick, choiceId));
      return;
    }
    if (!pick || !currentStep) return;
    if (choiceId.startsWith(GROUP)) {
      const id = choiceId.slice(GROUP.length);
      setPick({ ...pick, group: pick.group.includes(id) ? pick.group.filter((x) => x !== id) : [...pick.group, id] });
      return;
    }
    advance(applyChoice(pick, ahead?.choices.some((c) => c.id === choiceId) ? ahead : currentStep, choiceId));
  };

  const skipStep = () => {
    if (!pick || !currentStep || currentStep.required) return;
    advance(skipped(pick));
  };

  /** Starts an action; a drop location that answers the first step, or one that may come first, is applied right away. */
  const start = (action: ObjectAction, dropIds: string[] = []) => {
    if (sending) return;
    setMenuFor(null);
    setRuneSel([]);
    let p: Pick = { action, sel: initialSelection(action), step: 0, group: [] };
    const dropped = droppedChoice(p, dropIds);
    if (dropped) p = applyChoice(p, dropped.step, dropped.choice.id);
    advance(p);
  };

  const playCard = (id: string, dropIds: string[] = []) => {
    const list = actions.get(id)?.filter((a) => a.cmdType === "PLAY_CARD") ?? [];
    if (!list.length) sayBlocked(id);
    else if (list.length > 1) {
      setHover(null);
      setMenuFor(id);
    } else start(list[0], dropIds);
  };

  /** The place under a drop that the unit may move to. */
  const dropPlace = (id: string, dropIds: string[]): Choice | undefined =>
    (moveOf(id)?.requirement?.destinationChoices ?? []).find((d: Choice) => choiceObjectIds(d).some((x) => dropIds.includes(x)) || dropIds.includes(d.id));
  const moveUnitsTo = (unitIds: string[], dropIds: string[]) => {
    const move = moveOf(unitIds[0]);
    const dest = dropPlace(unitIds[0], dropIds);
    if (!move || !dest) {
      client.toast("这个单位不能移动到那里。");
      return;
    }
    const others = unitIds.slice(1).filter((u) => destinationsOf(u).includes(dest.id));
    submitPick({ action: move, sel: { targets: [], optionalCosts: [], destination: dest.id }, step: move.steps.length, group: others });
  };

  // ---------- clicks ----------
  const onObject = (id: string) => (e: MouseEvent) => {
    e.stopPropagation();
    if (suppressClick.current) {
      suppressClick.current = false;
      return;
    }
    if (sending) return;
    if (promptType === "MULLIGAN") {
      if (!me.zones.hand.includes(id)) return;
      const max = prompt?.view?.maxSelection ?? 2;
      setMulligan((cur) => (cur.includes(id) ? cur.filter((x) => x !== id) : cur.length < max ? [...cur, id] : cur));
      return;
    }
    if (pick) {
      const choiceId = legal.get(id);
      if (choiceId) choose(choiceId);
      return;
    }
    if (ruleChoice?.map.has(id)) {
      answerRule(ruleChoice.map.get(id)!);
      return;
    }
    if (cardChoice && legal.has(id)) {
      cardChoice.toggle(id);
      return;
    }
    if (isRune(id) && (tapIds.has(id) || recycleIds.has(id))) {
      setRuneSel((cur) => (cur.includes(id) ? cur.filter((x) => x !== id) : [...cur, id]));
      return;
    }
    const list = actions.get(id) ?? [];
    // Units go straight into moving: destinations light up and other units can join.
    const move = list.find((a) => a.cmdType === "MOVE_UNIT");
    if (move) {
      start(move);
      return;
    }
    // The card's own preview sits where its menu opens, so it gives way until the pointer comes back.
    if (list.length) {
      setHover(null);
      setMenuFor(menuFor === id ? null : id);
    } else {
      setMenuFor(null);
      if (blocked(id)) sayBlocked(id);
    }
  };

  const onZone = (zoneIds: string[]) => (e: MouseEvent) => {
    const rule = !pick ? zoneIds.map((z) => ruleChoice?.map.get(z)).find(Boolean) : undefined;
    if (rule) {
      e.stopPropagation();
      answerRule(rule);
      return;
    }
    // A battlefield offered in the decision box's card choice.
    const offered = !pick && cardChoice ? zoneIds.find((z) => legal.has(z)) : undefined;
    if (offered) {
      e.stopPropagation();
      cardChoice!.toggle(offered);
      return;
    }
    if (!pick) {
      setMenuFor(null);
      return;
    }
    e.stopPropagation();
    for (const z of zoneIds) {
      const choiceId = legal.get(z);
      if (choiceId) return choose(choiceId);
    }
  };

  // ---------- drag ----------
  const canDragHand = (id: string) => !pick && promptType !== "MULLIGAN" && Boolean(actions.get(id)?.some((a) => a.cmdType === "PLAY_CARD"));
  const canDragUnit = (id: string) => !pick && Boolean(moveOf(id));
  const beginDrag = (id: string, kind: Drag["kind"]) => (e: ReactPointerEvent) => {
    if (e.button !== 0 || sending) return;
    if (kind === "hand" ? !canDragHand(id) : !canDragUnit(id)) return;
    beginCardDrag(id, kind, e);
  };

  /** The hand card that would be played if it were let go now. */
  const dropPlays = drag?.active && drag.kind === "hand" && playsAt(drag.x, drag.y) ? drag.id : null;

  /** What the unit under the finger pays to move where it would be let go now. */
  const dropFee = () => {
    const move = drag?.kind === "unit" ? moveOf(drag.id) : undefined;
    const place = move && dropPlace(drag!.id, dropIdsAt(drag!.x, drag!.y));
    return place ? moveFee(move!, place.id, 1) : "";
  };

  // ---------- payment preview ----------
  // Runes a play will exhaust or recycle, shown before anything is sent: the half-built pick's chosen costs, or
  // the preset ones of the hand card under the pointer or being dragged (what a drop would pay with).
  const payPlan = useMemo(() => {
    const runeOf = (cost: string) => cost.split(":").pop() ?? cost;
    let costs: string[] = [];
    if (pick) {
      const paid = asPaid(pick);
      costs = [...pick.action.requiredCosts, ...paid.optionalCosts, ...(paid.legend ?? [])];
    }
    else {
      const id = dropPlays ?? hoverId;
      const play = id && me.zones.hand.includes(id) ? actions.get(id)?.find((a) => a.cmdType === "PLAY_CARD") : undefined;
      if (play) costs = [...play.presetCosts, ...(play.presetLegend ?? [])];
    }
    return { tap: new Set(costs.filter(isTap).map(runeOf)), recycle: new Set(costs.filter(isRecycle).map(runeOf)) };
  }, [pick, hoverId, dropPlays, actions, me.zones.hand]);

  // ---------- rendering ----------
  // While an echo is chosen for, the units taken before are only on offer again.
  const aimedAt = pick && (currentStep ? new Set(choosing!.sel.targets) : chosenTargets(pick.sel));
  // What the players have picked so far in a choice both see.
  const pickedByBoth = new Set(snapshot.timing.publicRuleChoices?.map((c) => c.objectId));
  const marksFor = (id: string): CardMark[] => {
    const o = objects[id];
    const marks: CardMark[] = [];
    const inGroup = Boolean(pick?.group.includes(id));
    if (menuFor === id || pick?.action.sourceObjectId === id || mulligan.includes(id) || aimedAt?.has(id) || inGroup || runeSel.includes(id))
      marks.push("selected");
    const chosenCard = !pick && Boolean(cardChoice?.picked.includes(id) || remake?.chosen.has(id));
    if (chosenCard) marks.push("selected");
    if ((pick || ruleChoice || cardChoice) && legal.has(id) && !inGroup && !chosenCard) marks.push("legal");
    // The same card is under the pointer in the decision box or pick bar.
    if (link?.from === "box" && link.id === id) marks.push("linked");
    // Units a play's costs use (chosen, or the only legal one taken automatically) show as picked.
    if (pick && [...pick.action.requiredCosts, ...pick.sel.optionalCosts].some((c) => !isTap(c) && !isRecycle(c) && c.split(":").pop() === id))
      marks.push("selected");
    if (pick && chosenLegend(pick)?.sourceObjectId === id) marks.push("selected");
    if (!pick && committed.includes(id)) marks.push("selected");
    if (quantity?.purpose === id) marks.push("selected");
    if (pickedByBoth.has(id)) marks.push("selected");
    if (!pick && actions.has(id)) marks.push(autoTapOf(id) != null ? "autopay" : "playable");
    if (endTurn.armed && leftover.includes(id)) marks.push("nudge");
    if (blocked(id)) marks.push("blocked");
    if (o?.isAttacking) marks.push("attacking");
    if (o?.isDefending) marks.push("defending");
    if (drag?.active && drag.id === id) marks.push("dragging");
    if (recent.has(id)) marks.push("recent");
    if (payPlan.recycle.has(id)) marks.push("payrecycle");
    else if (payPlan.tap.has(id) && !o?.isExhausted) marks.push("paytap");
    return marks;
  };

  const hoverCard: HoverHandler = (cardNo, object, from) => {
    if (dragRef.current?.active) return;
    // A tap is not a hover: touch reads a card by holding it (AUD-006).
    if (cardNo && touchPointer()) return;
    setHover(cardNo && from ? { cardNo, object, from, rect: previewAnchor(from) } : null);
  };
  useCardNameHover(hoverCard, objects);
  const [zoom, closeZoom] = useCardZoom(objects, () => {
    // Another finger is dragging a card.
    if (dragRef.current?.active) return false;
    setHover(null);
    // The finger that opened it is still down: moving on from here plays nothing.
    cancelDrag();
  });
  useHoverAutoClear(hover, setHover);

  const isClickable = (id: string) =>
    promptType === "MULLIGAN"
      ? me.zones.hand.includes(id)
      : pick
        ? legal.has(id)
        : legal.has(id) || actions.has(id) || blocked(id) || (isRune(id) && (tapIds.has(id) || recycleIds.has(id)));

  const renderObject: RenderObject = (id, size = "board", opts) => {
    const o = objects[id];
    const attachments = Object.values(objects).filter((x) => x.attachedToObjectId === id);
    const inHand = me.zones.hand.includes(id);
    const clickable = isClickable(id);
    const draggable = inHand ? canDragHand(id) : canDragUnit(id);
    // The tag of a gear with nothing of its own to do is a part of the unit's card: on a phone two of them cover most of it.
    const onUnit = (gear: string) =>
      isClickable(gear) ? {} : { onClick: clickable ? onObject(id) : undefined, onPointerDown: draggable ? beginDrag(id, "unit") : undefined };
    return (
      <div className={`obj${attachments.length ? " obj--equipped" : ""}`} key={id} data-oid={id}>
        <Card
          object={o}
          cardNo={o?.cardNo}
          size={size}
          peek={opts?.peek}
          animate={!opts?.still}
          marks={marksFor(id)}
          badge={pickBadges.get(id)}
          onClick={clickable ? onObject(id) : undefined}
          onPointerDown={draggable ? beginDrag(id, inHand ? "hand" : "unit") : undefined}
          onHover={hoverCard}
        />
        {/* Attached equipment: a tag per gear pinned across the unit's lower card, above its corner numbers. */}
        {attachments.length > 0 && (
          <div className="obj__gear" style={{ "--gear-n": attachments.length } as CSSProperties}>
            {attachments.map((a) => (
              <div key={a.objectId} className="obj__gear-item" data-oid={a.objectId} {...onUnit(a.objectId)}>
                <GearTag
                  object={a}
                  marks={marksFor(a.objectId)}
                  badge={pickBadges.get(a.objectId)}
                  onClick={isClickable(a.objectId) ? onObject(a.objectId) : undefined}
                  onHover={hoverCard}
                />
                {menuFor === a.objectId && (
                  <ActionMenu
                    actions={actions.get(a.objectId) ?? []}
                    hideRecycles={(me.runePool.power ?? 0) < 1}
                    onPick={(act) => start(act)}
                    onClose={() => setMenuFor(null)}
                  />
                )}
              </div>
            ))}
          </div>
        )}
        {menuFor === id && (
          <ActionMenu
            actions={actions.get(id) ?? []}
            badges={pickBadges}
            hideRecycles={(me.runePool.power ?? 0) < 1}
            onPick={(a) => start(a)}
            onClose={() => setMenuFor(null)}
          />
        )}
      </div>
    );
  };

  // Offered in the decision box with its play, and with its refusal where the play cannot simply be left out.
  const askedPlays = effectPlays(actions, snapshot, meId, objects);
  const effectPlayCardNo = (id: string, list: ObjectAction[]) =>
    objects[id]?.cardNo ??
    (snapshot.stack?.find((item) => item.sourceObjectId === id)?.cardNo as string | undefined) ??
    list.map((a) => a.candidate.sources?.find((c) => c.id === id)).map((c) => c && choiceCardNo(c.label, c.id)).find(Boolean);
  const freePlay = (list: ObjectAction[]) => list.some((a) => a.cmdType === "PLAY_CARD" && a.detail === "免费");
  const skipPlay = useSecondPress(askedPlays.some(([, list]) => freePlay(list)), moment, () => skip && void client.submit(withoutPlay(skip)));
  const effectPlayPanel = (
    <>
      {askedPlays.length > 0 && (
        <div className="panel panel--plays">
          {askedPlays.map(([id, list]) => {
            const play = list.find((a) => a.cmdType === "PLAY_CARD");
            const marks: CardMark[] = [pick?.action.sourceObjectId === id ? "selected" : "playable"];
            if (skipPlay.armed && freePlay(list)) marks.push("nudge");
            return (
              <div key={id} className="effectplay" data-link-id={objects[id] ? id : undefined}>
                <Card
                  cardNo={effectPlayCardNo(id, list)}
                  size="board"
                  marks={marks}
                  onClick={play && !busy ? () => start(play) : undefined}
                  onHover={hoverCard}
                  animate={false}
                />
                <div className="tempo">
                  {list.map((a) => {
                    // Side by side there is room for the price; which runes pay it shows once the play is being put together.
                    const price = askedPlays.length > 1 ? a.detail?.split(" · ").filter((p) => !p.startsWith("自动横置")).join(" · ") : a.detail;
                    return (
                      <button key={a.key} className={`btn btn--wide${a.cmdType === "PLAY_CARD" ? " btn--primary" : ""}`} title={a.detail} disabled={busy} onClick={() => start(a)}>
                        {a.label}
                        {price && <> · <span>{price}</span></>}
                      </button>
                    );
                  })}
                </div>
              </div>
            );
          })}
        </div>
      )}
      {skip && (
        <button className={`btn btn--ghost btn--wide${skipPlay.armed ? " btn--armed" : ""}`} disabled={busy} onClick={skipPlay.press}>
          {skipPlay.armed ? "还能免费打出，确定不打？" : "不打出，继续"}
        </button>
      )}
    </>
  );

  const battlefields: TableBattlefield[] = snapshot.table?.battlefields ?? [];
  const zoneIds = zoneView ? snapshot.players[zoneView.playerId]?.zones[zoneView.zone] ?? [] : [];
  // The result waits for the deciding point to land on the board (the overlay's marks last 1.5 s), and can be put
  // aside to look at the final board; the next game's result shows again.
  const [looking, setLooking] = useState(false);
  const [landed, setLanded] = useState(false);
  useEffect(() => {
    setLooking(false);
    setLanded(false);
    if (!over) return;
    const t = setTimeout(() => setLanded(true), 1300);
    return () => clearTimeout(t);
  }, [over]);
  const series = snapshot.series;
  const matchContinues = Boolean(series && series.bestOf > 1 && series.phase !== "finished");
  useResultSounds(over, snapshot.timing.winnerPlayerId === meId);
  // The result page takes over; a series' next game starts with the list closed.
  useEffect(() => {
    if (over) setHistoryOf(null);
  }, [over]);
  const handRef = useRef<HTMLDivElement>(null);
  const handStep = useHandFit(handRef, me.zones.hand.length);
  // During the mulligan the server already holds the first turn's player as the turn player.
  const firstPlayerId = snapshot.timing.turnPlayerId || snapshot.activePlayerId;
  // In practice the opponent's name is the bot's generated handle; it reads as 电脑, as in the record.
  const practice = usePractice();
  const vsComputer = practice?.roomId === state.roomId;
  // The opponent's nickname, looked up as anywhere else; the computer has no account and keeps its own name.
  const oppNick = useDisplayName(vsComputer ? null : opp?.id);
  const oppName = vsComputer ? "电脑" : oppNick || "对手";
  const firstTurnText = firstPlayerId ? (firstPlayerId === meId ? "你先手" : `${oppName}先手`) : undefined;
  // A new game opens with its battlefields and first player before the mulligan, once per game in this browser.
  // It waits for the battlefields: the first mulligan snapshot may arrive before the table is laid out.
  const opening = useOpening(
    inMulligan && !me.mulliganCompleted && battlefields.some((bf) => bf.cardNo) ? `${state.roomId}:${series?.gameNumber ?? 1}` : null,
  );
  const heroActions = (id: string) => (actions.get(id) ?? []).filter((a) => a.cmdType !== "MOVE_UNIT");
  const pickOtherActions = pick && !currentStep?.repeat ? (actions.get(pick.action.sourceObjectId) ?? []).filter((a) => a.key !== pick.action.key) : [];
  const dragObject = drag?.active ? objects[drag.id] : undefined;
  const ghostPlace = (d: Drag) => {
    if (!d.touch) return { left: d.x - d.ox, top: d.y - d.oy };
    // The part of the page in sight, which a page that was zoomed in shows only so much of.
    const { offsetLeft, offsetTop, width } = window.visualViewport!;
    const px = { "--x": d.x, "--y": d.y, "--finger": onScreen(16), "--left": offsetLeft, "--right": offsetLeft + width, "--top": offsetTop };
    return Object.fromEntries(Object.entries(px).map(([name, n]) => [name, `${n}px`])) as CSSProperties;
  };
  const actsInHandRow = useActsInHandRow();
  const onHeroAction = (a: ObjectAction) => (a.cmdType === "PLAY_CARD" ? void playCard(a.sourceObjectId) : start(a));
  const goal = snapshot.timing.winningScore || 8;
  // The battlefield a spell duel is about, and who holds its focus (null while a rule choice is pending).
  const duel = snapshot.timing.spellDuel;
  const duelAt = duel?.isActive && !duel.isClosed ? duel.battlefieldObjectId : null;
  const focusHolder = snapshot.timing.focusPlayerId;
  const passFocus = enabledCandidate(prompt, "PASS_FOCUS") ? () => void client.submit({ cmdType: "PASS_FOCUS" }) : null;

  return (
    <LayoutGroup>
      <div className={`table${drag?.active ? " is-dragging" : ""}`} onClick={() => setMenuFor(null)}>
        <ScoreSpine me={me} opp={opp} goal={goal} point={matchPoint(snapshot)} clock={snapshot.clock} ranked={snapshot.rankedClock} />
        <RankedWarning clock={snapshot.clock} ranked={snapshot.rankedClock} me={me.id} opp={opp?.id} />

        <div className="board">
          <Ambient variant="table" />
          <div className="board__rift" aria-hidden />
          {opp && <OpponentHand player={opp} />}
          {opp && (
            <Side
              player={opp}
              side="opp"
              render={renderObject}
              onZone={onZone}
              legal={legal}
              onOpenZone={setZoneView}
              heroActions={heroActions}
              onHeroAction={() => {}}
            />
          )}

          <div className="fields">
            {/* The last plays sit at the top of the right gutter, beside the battlefields and clear of both sides' piles. */}
            {!over && <LastPlayed meId={meId} plays={state.plays?.records ?? []} onHover={hoverCard} onOpen={setHistoryOf} />}
            {/* The way into the whole chain, in the last plays' place while anything waits on it. */}
            {!over && <ChainChip snapshot={snapshot} meId={meId} open={chainOpen} onToggle={toggleChain} />}
            {/* The tempo controls sit at the foot of the right gutter, next to the player's own side and hand. */}
            {!over && (
              <Dock
                prompt={prompt}
                pending={busy}
                endTurn={endTurn}
                respond={awaitingResponse && !effectPlay}
                waiting={!prompt?.actionable && snapshot.timing.roomStatus === "IN_PROGRESS" && promptType !== "MULLIGAN" ? prompt?.view?.message : undefined}
              />
            )}
            {battlefields.map((bf) => (
              <Battlefield
                key={bf.battlefieldObjectId}
                bf={bf}
                meId={meId}
                oppId={opp?.id}
                objects={objects}
                render={renderObject}
                onZone={onZone}
                legal={legal}
                hover={hoverCard}
                related={prompt?.view?.relatedBattlefieldId === bf.battlefieldObjectId}
                chainPending={(snapshot.stack?.length ?? 0) > 0}
                conquest={over ? null : conquestOutcome(bf, battlefields, meId, opp?.id, me?.score ?? 0, goal)}
                focus={!over && duelAt === bf.battlefieldObjectId && focusHolder ? (focusHolder === meId ? "me" : "opp") : null}
                passFocus={!over && duelAt === bf.battlefieldObjectId ? passFocus : null}
                pending={busy}
                mark={
                  !pick && (cardChoice?.picked.includes(bf.battlefieldObjectId) || remake?.chosen.has(bf.battlefieldObjectId))
                    ? "picked"
                    : link?.from === "box" && link.id === bf.battlefieldObjectId
                      ? "linked"
                      : null
                }
              />
            ))}
          </div>

          <Side
            player={me}
            side="me"
            render={renderObject}
            onZone={onZone}
            legal={legal}
            onOpenZone={setZoneView}
            heroActions={heroActions}
            onHeroAction={onHeroAction}
            actsInHandRow={actsInHandRow}
            onOpenDeck={matchDeck ? () => setDeckOpen(true) : undefined}
            runeBar={
              runeSel.length > 0 ? (
                <RuneBar
                  selected={runeSel}
                  tapIds={tapIds}
                  recycleIds={recycleIds}
                  pending={busy}
                  onSelectAll={() => setRuneSel([...new Set([...runeSel, ...tapIds])])}
                  onCancel={() => setRuneSel([])}
                  onRun={async (mode) => {
                    const ready = runeSel.filter((r) => tapIds.has(r));
                    const recyclable = runeSel.filter((r) => recycleIds.has(r));
                    setRuneSel([]);
                    if (mode === "tap") await runRuneCommand("TAP_RUNE", ready);
                    else if (mode === "recycle") await runRuneCommand("RECYCLE_RUNE", recyclable);
                    else {
                      await runRuneCommand("TAP_RUNE", ready);
                      // Re-read the server's recyclable list after tapping; it decides what is legal now.
                      const fresh = new Set((enabledCandidate(client.state.prompt, "RECYCLE_RUNE")?.sources ?? []).map((s) => s.id));
                      await runRuneCommand("RECYCLE_RUNE", recyclable.filter((r) => fresh.has(r)));
                    }
                  }}
                />
              ) : null
            }
          />

          <AnimatePresence>
            {showMulligan && !opening.active && (
              <MulliganPanel
                hand={mulliganHand}
                objects={objects}
                mulligan={swap ? swap.out : mulligan}
                pending={busy}
                order={firstTurnText}
                choosing={promptType === "MULLIGAN" && Boolean(prompt?.actionable) && !swap}
                swapping={Boolean(swap)}
                waiting={inMulligan && !(promptType === "MULLIGAN" && prompt?.actionable)}
                fresh={drawn}
                opponent={{ count: opp?.zones.handHidden ?? 0, choosing: inMulligan && !opp?.mulliganCompleted, gen: oppGen }}
                onCard={onObject}
                onSubmit={submitMulligan}
              />
            )}
          </AnimatePresence>
          <AnimatePresence>
            {opening.active && (
              <OpeningReveal
                key="opening"
                battlefields={battlefields}
                meId={meId}
                oppName={oppName}
                order={firstTurnText}
                orderMine={firstPlayerId === meId}
                onDone={opening.end}
              />
            )}
          </AnimatePresence>

          <div className="hand-row">
            {actsInHandRow && <HeroActsRow player={me} heroActions={heroActions} onHeroAction={onHeroAction} />}
            <div
              ref={handRef}
              className={`hand${handStep === null ? "" : " hand--flat"}${promptType === "MULLIGAN" || showMulligan ? " hand--mulligan" : ""}`}
              style={{ ["--cards" as string]: me.zones.hand.length, ...(handStep !== null && { ["--hand-step" as string]: `${handStep}px` }) }}
              aria-label="你的手牌"
            >
              {me.zones.hand.map((id, i) => {
                const n = me.zones.hand.length;
                // A hand too long for its row lies flat (useHandFit), so every card keeps a strip to click.
                const spread = handStep === null ? Math.min(5, 40 / Math.max(n, 1)) : 0;
                const angle = (i - (n - 1) / 2) * spread;
                return (
                  <div
                    className="hand__card"
                    key={id}
                    style={{ transform: `rotate(${angle}deg) translateY(${Math.abs(angle) * 1.6}px)`, ["--fan" as string]: `${angle}deg`, ["--i" as string]: i }}
                    {...handTilt}
                  >
                    {renderObject(id, "hand")}
                  </div>
                );
              })}
            </div>
          </div>

          {awaitingResponse && !over && <div className="respond" aria-hidden />}

          <AnimatePresence>
            {pick && (
              <PickBar
                key="pickbar"
                pick={pick}
                cardNo={effectPlayCardNo(pick.action.sourceObjectId, [pick.action])}
                step={currentStep}
                choices={stepChoices}
                otherActions={pickOtherActions}
                onOtherAction={(a) => start(a)}
                moveFee={(dest) => moveFee(pick.action, dest, pick.group.length + 1)}
                objects={objects}
                badges={pickBadges}
                link={link}
                onChoose={choose}
                onSkip={skipAllowed ? skipStep : undefined}
                onToggleCost={(id) => setPick(toggleCost(pick, id))}
                onSetCosts={(costs) => setPick(withCosts(pick, costs))}
                onLegend={(id) => setPick(chooseLegend(pick, id))}
                onLegendRune={(id) => setPick(toggleLegendRune(pick, id))}
                onConfirm={() => submitPick(pick)}
                onBack={(k) => setPick(rewind(pick, k))}
                onCancel={() => setPick(null)}
              />
            )}
          </AnimatePresence>

          <ChainViewer
            snapshot={snapshot}
            objects={objects}
            meId={meId}
            oppName={oppName}
            open={chainOpen && !over}
            onClose={closeChain}
            onPlays={state.plays?.records.length ? () => setHistoryOf("opp") : undefined}
            onHover={hoverCard}
          />

          {!over && (
            <PlayHistory
              side={historyOf}
              plays={state.plays}
              meId={meId}
              oppName={oppName}
              onSide={setHistoryOf}
              onClose={closeHistory}
              onHover={hoverCard}
            />
          )}

          {deckOpen && matchDeck && <DeckViewer deck={matchDeck} meId={meId} objects={objects} onClose={() => setDeckOpen(false)} />}

          {zoneView && (
            <ZoneViewer
              zoneView={zoneView}
              zoneIds={zoneIds}
              objects={objects}
              heroActions={heroActions}
              hoverCard={hoverCard}
              onClose={() => setZoneView(null)}
              onAction={(a) => start(a)}
            />
          )}

          <TurnBanner banner={over ? null : banner} turnNumber={snapshot.turnNumber} />

          {/* A lost connection has its own strip in the same place. */}
          <SendingNote waiting={busy && !state.connectionNote} />

          {over && landed && looking && (
            <button className="btn btn--primary result__back" onClick={() => setLooking(false)}>
              回到结算
            </button>
          )}
          {over && landed && !looking && (
            <ResultPanel
              winner={snapshot.timing.winnerPlayerId ?? null}
              meId={meId}
              me={me}
              opp={opp}
              series={series}
              summaries={snapshot.gameSummaries ?? []}
              matchContinues={matchContinues}
              rating={snapshot.ranked && state.rating?.roomId === state.roomId ? state.rating : null}
              reason={endReason(state.eventBatches, meId, oppName)}
              rematchable={practice?.roomId !== state.roomId}
              outgoing={state.outgoing}
              onLook={() => setLooking(true)}
            />
          )}
        </div>

        <Rail
          state={state}
          snapshot={snapshot}
          prompt={prompt}
          objects={objects}
          onHover={hoverCard}
          effectPlay={
            effectAsks && {
              source: { objectId: effectAsks.sourceObjectId ?? "", cardNo: effectAsks.sourceCardNo } as GameObject,
              note: effectPlay ? effectPlayNote(effectPlay.reason, askedPlays.flatMap(([, list]) => list.filter((a) => a.cmdType === "PLAY_CARD"))) : effectChoiceNote(effectAsks.reason),
            }
          }
          // While a play is being put together its bar is the one place to answer; the offer comes back on 取消.
          plays={pick || !(askedPlays.length || skip) ? null : effectPlayPanel}
          remake={
            remake && {
              title: remake.parts.some((p) => p.modes.length || p.places.some((row) => row.options.some((o) => o.answer))) ? "重新选择" : "重选目标",
              source: { objectId: remake.spell?.sourceObjectId ?? "", cardNo: remake.spell?.cardNo } as GameObject,
              panel: <RemakePanel remake={remake} snapshot={snapshot} objects={objects} meId={meId} onTable={onTable} badges={badges} link={link} />,
            }
          }
          cardChoice={cardChoice}
          choiceOnTable={choiceOnTable || ruleOnTable}
          badges={badges}
          link={link}
        />

        <ChainArrows snapshot={snapshot} meId={meId} />
        <GpuFx snapshot={snapshot} meId={meId} batches={state.eventBatches} prompt={prompt} pending={state.pending} quiet={showMulligan || opening.active || Boolean(state.connectionNote)} game={`${state.roomId}:${gameNumber ?? 1}`} />
        <EventFx meId={meId} />
        <RewindFx meId={meId} />
        <Stage meId={meId} />
        <Flights snapshot={snapshot} meId={meId} batches={state.eventBatches} quiet={showMulligan || opening.active} />
        <Danmaku chat={state.chat} meId={meId} />
        <TablePings snapshot={snapshot} meId={meId} />
        {/* The result page is the last word: a late play or reveal does not cover it. */}
        {!over && <Spotlight meId={meId} />}
        {!over && <RevealShow meId={meId} />}
        <AnimatePresence>{zoom && <CardZoom key={zoom.object?.objectId ?? zoom.cardNo} {...zoom} onClose={closeZoom} />}</AnimatePresence>
        <AnimatePresence>{hover && !zoom && !drag?.active && (
            <HoverPreview
              key={hover.cardNo + (hover.object?.objectId ?? "")}
              {...hover}
              docked={Boolean(hover.object && me.zones.hand.includes(hover.object.objectId))}
              note={hoverBlocked ? playBlock.reasonOf(hoverId!) : undefined}
            />
          )}</AnimatePresence>
        {drag?.active && (
          <div
            className={`dragghost${drag.touch ? " dragghost--touch" : ""}`}
            style={ghostPlace(drag)}
            aria-hidden
          >
            <Card object={dragObject} cardNo={dragObject?.cardNo} size={drag.kind === "hand" ? "hand" : "board"} animate={false} />
            {(drag.kind === "unit" || dropPlays) && (
              <span className="dragghost__hint">
                {drag.kind === "hand" ? (autoTapOf(drag.id) ? `松手打出 · 自动横置 ${autoTapOf(drag.id)} 枚符文` : "松手打出") : dropFee() ? `松手移动 · 需付 ${dropFee()}` : "拖到战场或基地"}
              </span>
            )}
          </div>
        )}
      </div>
    </LayoutGroup>
  );
}
