// Shapes mirror src/Riftbound.Contracts/Protocol.cs as serialized by the hub (camelCase).
// Only the fields the battle table reads are typed; everything else stays loose.

export type ServerMessage<T> = {
  type: string;
  roomId: string;
  playerId: string;
  serverTick: number;
  payload: T;
  /** Where an event batch sits in the room's history (#955); only event messages carry it. */
  eventPosition?: EventPosition | null;
};

/**
 * An event batch's step, the step of the batch before it on the same path (0 for a game's first), and the turn it
 * ran in; a batch that begins a new turn names that one as next. Steps rise across rewind branches.
 */
export type EventPosition = {
  gameNumber: number;
  step: number;
  previousStep: number;
  turnNumber: number;
  turnPlayerId: string;
  nextTurnNumber: number;
  nextTurnPlayerId: string;
};

/** One page of this seat's event batches for the current game (RequestEventHistory). */
export type EventHistoryPage = {
  gameNumber?: number | null;
  headStep: number;
  nextAfterStep?: number | null;
  batches: ServerMessage<GameEvent[]>[];
  error?: { code: string; message: string } | null;
};

export type PlayerSession = { playerId: string; seat: string; reconnectToken: string };

/** Mirrors an item of GET /dev/players/{id}/unfinished-matches (ADR 0008). */
export type UnfinishedMatch = {
  roomId: string;
  status: string;
  updatedAt: string;
  players: { playerId: string; seat?: string }[];
  /** The room still loads on this build: join it again. */
  canRecoverDirectly: boolean;
  /** Its last snapshot can open a new room (续开). */
  canResume: boolean;
  resumeError?: string | null;
};

export type Location = {
  playerId: string;
  zone: string;
  zoneKind: string;
  zoneLabel: string;
  battlefieldObjectId?: string | null;
};

export type GameObject = {
  objectId: string;
  cardNo?: string | null;
  damage: number;
  power: number;
  basePower: number;
  effectivePower: number;
  /** What it deals in the battle it fights in: 0 where it can deal nothing, none outside a battle. */
  combatDamage?: number | null;
  isExhausted: boolean;
  isFaceDown: boolean;
  isAttacking: boolean;
  isDefending: boolean;
  tags: string[];
  manaCost: number;
  attachedToObjectId?: string | null;
  ownerId: string;
  controllerId?: string | null;
  location: Location;
  untilEndOfTurnEffects?: unknown[];
  /** Present only while the card is empowered; the count is how many times (at most three). */
  isEmpowered?: boolean;
  empowermentCount?: number;
  /** Units only (#491): how many boons the unit has, each +1 might. Absent on older servers. */
  boonCount?: number;
  /** True while an effect keeps the object from taking damage (sent as false once it has moved this turn). */
  cannotTakeDamage?: boolean;
};

export type Zones = {
  mainDeckCount: number;
  runeDeckCount: number;
  hand: string[];
  handHidden: number;
  base: string[];
  baseCards: string[];
  baseRunes: string[];
  battlefields: string[];
  graveyard: string[];
  banished: string[];
  legendZone: string[];
  championZone: string[];
};

export type RunePool = { mana: number; power: number; untypedPower: number; powerByTrait: Record<string, number> };

export type SnapshotPlayer = {
  id: string;
  name: string;
  seat: string;
  ready: boolean;
  handSize: number;
  score: number;
  experience: number;
  deckSubmitted: boolean;
  mulliganCompleted: boolean;
  runePool: RunePool;
  zones: Zones;
  objects: Record<string, GameObject>;
};

/** Mirrors SnapshotTableStandbySlotDto: objectId is present only when this viewer may know the card. */
export type StandbySlot = {
  slotId: string;
  battlefieldObjectId: string;
  sidePlayerId?: string | null;
  controllerId?: string | null;
  visible: boolean;
  state: string;
  isFaceDown: boolean;
  objectId?: string;
};

export type TableBattlefield = {
  index: number;
  battlefieldObjectId: string;
  zonePlayerId: string;
  cardNo?: string | null;
  controllerId?: string | null;
  status: string;
  contested: boolean;
  occupantObjectIds: string[];
  unitsBySide: Record<string, string[]>;
  standbyObjectIds: string[];
  standbySlots: StandbySlot[];
  faceDownStandbyCount: number;
  hiddenStandbyCount: number;
  scoredThisTurn: boolean;
  /** Who scored here this turn; each player scores a battlefield at most once a turn. */
  scoredThisTurnPlayerIds?: string[];
  pendingTaskKinds: string[];
  /**
   * What conquering here now would bring each player (#1000): SCORE, WIN, SCORED, DRAW_CARD or PREVENTED, with the public
   * cards that turn the point into a draw or prevent it. Absent on older servers.
   */
  conquestOutcomeByPlayer?: Record<string, { kind: string; sourceObjectIds?: string[] }>;
};

export type StackItem = Record<string, unknown> & {
  stackItemId?: string;
  sourceObjectId?: string;
  cardNo?: string;
  controllerId?: string;
};

/** Mirrors SealedPoolDto in src/Riftbound.Contracts/SealedContracts.cs; only ever sent to its owner. */
export type SealedPackCard = { cardNo: string; slot: string; foil: boolean };
export type SealedPool = {
  /** Null for a custom mix of sets; each pack then names its own set. */
  setCode: string | null;
  packs: { setCode?: string; cards: SealedPackCard[] }[];
  pool: { cardNo: string; count: number }[];
  /** How many traits a deck may use, when a draft's picks cannot make 25 main-deck cards in three. */
  traitLimit?: number | null;
};

/** Mirrors MatchSeriesDto. */
export type MatchSeries = {
  bestOf: number;
  gameNumber: number;
  wins: Record<string, number>;
  phase: "choosing_play_order" | "submitting_decks" | "playing" | "finished";
  usedBattlefields: Record<string, string[]>;
  playOrderChooserPlayerId?: string | null;
  /** This player's own configuration when the next game must reuse it; never the opponent's. */
  lockedDeck?: SealedLockedDeck | null;
};

/** What one player did in one finished game, as the server counted it (GameSummaryRules). */
export type GamePlayerStats = { cardsPlayed: number; battlefieldsConquered: number; battlefieldsHeld: number; cardsDrawn: number };
/** One finished game of a match: its number, how many turns it ran and each player's counts, in seat order. */
export type GameSummary = { gameNumber: number; turnCount: number; players: Record<string, GamePlayerStats> };

export type SealedLockedDeck = { legendCardNo: string; championCardNo: string; mainDeck: string[]; runeDeck: string[]; battlefields: string[]; additionalLegendCardNos?: string[] | null };

export type Snapshot = {
  tick: number;
  /** A ranked ladder game (#1076): only the two queued players sit, and its result moves both ratings. */
  ranked?: boolean;
  /** Set only for a practice match against the computer and for a tournament table. */
  mode?: "practice" | "tournament" | null;
  turnNumber: number;
  activePlayerId: string;
  players: Record<string, SnapshotPlayer>;
  stack: StackItem[];
  timing: {
    phase: string;
    timingState: string;
    turnPlayerId: string;
    priorityPlayerId?: string | null;
    focusPlayerId?: string | null;
    winnerPlayerId?: string | null;
    winningScore: number;
    roomStatus: string;
    battle?: {
      isActive: boolean;
      battlefieldObjectId?: string | null;
      attackerObjectIds: string[];
      defenderObjectIds: string[];
      damageAssignment?: { isPending: boolean };
    };
    spellDuel?: { isActive: boolean; isClosed?: boolean; battlefieldObjectId?: string | null; focusPlayerId?: string | null };
    /** A resolving effect waits for its player to play a card (幽灵主母 plays a unit from the graveyard); the source is the card it is of. */
    pendingEffectPlay?: { playerId: string; optional: boolean; step: string; reason: string; sourceObjectId?: string; sourceCardNo?: string } | null;
    /** The spell in the middle of resolving, off the chain already, while a card it has played is. Its id is no chain item's. */
    resolvingSpell?: { stackItemId: string; controllerId: string; sourceObjectId: string; cardNo: string } | null;
    /** What players have picked so far in a choice both see, one after the other (圣裁之刻, 国王诏令, 终局对决). */
    publicRuleChoices?: { playerId: string; kind: string; objectId: string; cardName: string }[];
    /** The payment or rule choice being answered; choiceKind names which question a rule choice is. */
    pendingPayment?: { playerId: string; paymentWindow: string; choiceKind?: string | null } | null;
  };
  turnState: string;
  table?: {
    viewerPlayerId: string;
    players: { playerId: string; seat: string; perspective: string; isViewer: boolean }[];
    battlefields: TableBattlefield[];
  };
  format?: string;
  setCode?: string | null;
  bestOf?: number;
  series?: MatchSeries | null;
  sealedPool?: SealedPool | null;
  /** Ordered custom pack mix (unofficial); absent for a single-set room. */
  sealedPacks?: SealedPackChoice[] | null;
  /** A two-player draft room (unofficial): each picks from the pack in hand, then builds from their 52 picks. */
  twoPlayerDraft?: boolean;
  /** The sets of a draft's four rounds of packs, in opening order; both players open the same set each round. */
  draftSets?: string[] | null;
  /** This player's side of the draft while it lasts; gone after the last pick, when the pools are dealt. */
  draft?: DraftHand | null;
  sideboardCounts?: Record<string, number> | null;
  /** Every finished game of this match so far; absent before the first one ends. */
  gameSummaries?: GameSummary[] | null;
  openingRule?: string;
  /** Present in city rooms and constructed best-of-three rooms; deck, battlefield and sideboard are the viewer's own. */
  openingSetup?: OpeningSetup | null;
  /** In a quick or ranked room, the deck the viewer queued with (#1096); the room is seated with it and only asks to ready. */
  queuedDeck?: (OpeningDeck & { sideboard?: string[] | null }) | null;
  /** In a quick or ranked room, when it closes unless both are ready (#1718); gone once they are. */
  matchmakingReadyDeadlineUtc?: string | null;
  /** The room lets its players rewind the current game by mutual consent (player-made rooms only). */
  rewindAllowed?: boolean;
  /** How many steps of the current game a rewind can go back before; the steps are read when they are to be shown. */
  rewindTargetCount?: number;
  /** The latest of those steps: the last command that counts as one, an agreed rewind included. */
  lastRewindTargetStep?: number;
  /** A rewind waiting for the other player's answer. */
  rewindRequest?: RewindRequest | null;
  /** Thinking time and game time, for display only; absent until the opening mulligan starts the game's clock. */
  clock?: MatchClock | null;
  /** Ranked games only, while the game runs: what is left before a timeout, idle or abandon loss (#1099). */
  rankedClock?: RankedClock | null;
};

/**
 * Mirrors MatchClockDto. Totals as of `asOfUtc` on the server's clock; a player's time runs while their prompt is
 * actionable, the game's from the mulligan until it ends, and both stop for good once the game is over.
 */
export type MatchClock = {
  playerElapsedMs: Record<string, number>;
  runningPlayerIds: string[];
  matchElapsedMs: number;
  matchRunning: boolean;
  asOfUtc: string;
};

/**
 * Mirrors RankedClockDto, captured with the snapshot's `clock`. Each player has a total budget for the game; whoever
 * holds a decision has an idle limit on it; a player who drops has `disconnectGraceMs` from `disconnectedSinceUtc`
 * to come back. Running out of any of them loses the game.
 */
export type RankedClock = {
  asOfUtc: string;
  totalRemainingMs: Record<string, number>;
  idleRemainingMs: Record<string, number>;
  disconnectedSinceUtc: Record<string, string>;
  disconnectGraceMs: number;
};

/** Mirrors RewindTargetDto: `step` is the room event sequence of that command's first event. */
export type RewindTarget = {
  step: number;
  gameNumber: number;
  turnNumber: number;
  playerId: string;
  description: string;
  /** ACTION, or UNDO_REWIND for taking back the last accepted rewind (see game/rewind.ts). */
  kind?: string;
};
/** Mirrors RewindTargetListDto: the current game's targets, oldest first, as this seat may read them. */
export type RewindTargetList = { gameNumber?: number | null; targets: RewindTarget[]; error?: { code: string; message: string } | null };
/** Mirrors RewindRequestDto. */
export type RewindRequest = { requestStep: number; requesterPlayerId: string; targetStep: number };
/** Mirrors RewindCandidateDto: REQUEST_REWIND, or ACCEPT/REJECT/CANCEL_REWIND for a pending request. */
export type RewindCandidate = { action: string; requestStep?: number };

/** Mirrors OpeningSetupDto. */
export type OpeningSetup = {
  /** A best-of-three city room also passes through CHOOSE_PLAY_ORDER, CHOOSE_BATTLEFIELD and READY between games. */
  stage: "REGISTER_DECKS" | "SIDEBOARD" | "PLAYING" | "CHOOSE_PLAY_ORDER" | "CHOOSE_BATTLEFIELD" | "READY";
  firstPlayerId: string;
  secondPlayerId: string;
  ownBattlefieldCardNo?: string | null;
  sideboard?: string[] | null;
  /** Best-of-three only: the viewer's registered deck as it stands now, so another device can carry on. */
  ownDeck?: OpeningDeck | null;
};

/** Mirrors OpeningDeckDto. */
export type OpeningDeck = {
  legendCardNo: string;
  championCardNo: string;
  mainDeck: string[];
  runeDeck: string[];
  battlefields: string[];
  additionalLegendCardNos?: string[] | null;
};

export type Choice = { id: string; label: string; reason?: string | null; objectIds?: string[] };

export type SelectionStep = { role: string; label: string; required: boolean; choices: Choice[] };

export type Binding = {
  field: string;
  source: string;
  required: boolean;
  asArray: boolean;
  omitEmpty: boolean;
  metadataKey?: string;
  metadataKeys?: string[];
};

export type Candidate = {
  action: string;
  label: string;
  enabled: boolean;
  reason: string;
  sources?: Choice[];
  targets?: Choice[];
  destinations?: Choice[];
  modes?: Choice[];
  optionalCosts?: Choice[];
  metadata?: Record<string, any>;
  selectionSteps?: SelectionStep[];
  commandTemplate?: { cmdType: string; bindings: Binding[] };
  presentation?: { category: string; intent: string; uiHint: string; priority: number };
};

export type PromptView = {
  type: string;
  title: string;
  message: string;
  relatedBattlefieldId?: string;
  relatedStackItemId?: string;
  relatedBattleId?: string;
  minSelection?: number;
  maxSelection?: number;
  metadata?: Record<string, any>;
};

export type Prompt = {
  playerId: string;
  actionable: boolean;
  reason: string;
  actions: string[];
  promptId?: string;
  /** The tick of the board it belongs to; every prompt the server pushes carries it. */
  snapshotTick: number;
  candidates?: Candidate[];
  view?: PromptView;
  /** Rewind actions, offered in any window alongside (not inside) the rule candidates. */
  rewindCandidates?: RewindCandidate[];
  /** 手动让过 (#1237): every window stops for this player, even with only a pass to make. Only the player's own. */
  stopAtEveryWindow?: boolean;
  /** Choosing again for a spell taken over (#1574). Only the player asked has it. */
  spellChoiceRemake?: SpellChoiceRemake;
};

/** The spell being chosen for again as it stands, and what each choice of the question changes. Everything counts from 0. */
export type SpellChoiceRemake = {
  stackItemId: string;
  /** One for each time the spell takes effect. A target this player cannot see is null; a place is "BASE:<player>" or "BATTLEFIELD:<id>", "" for none. */
  executions: {
    effectKind: string;
    targetObjectIds: (string | null)[];
    targetLegal: boolean[];
    destination: string;
    destinationLegal: boolean;
    movementDestinations: string[];
    movementDestinationLegal: boolean[];
    /** When it takes effect: 炫音返场 goes by the order of its text, whichever effect was chosen first. */
    resolutionOrder?: number;
  }[];
  /** `position` is the target's place in the list, for a DESTINATION the one that goes there (none where all go together). */
  optionsById: Record<
    string,
    { kind: "TARGET" | "REMOVE" | "MODE" | "DESTINATION" | "KEEP_ALL" | "CONFIRM"; executionIndex?: number | null; position?: number | null; valueId?: string | null }
  >;
};

export type GameEvent = {
  kind: string;
  description: string;
  payload: Record<string, unknown>;
  /** Mirrors GameEventObjectRef; the server sends a card this viewer may not see as objectId "HIDDEN", isHidden. */
  objectRefs?: { objectId: string; role: string; cardNo?: string | null; controllerId?: string | null; isHidden?: boolean; isFaceDown?: boolean }[] | null;
};

export type CommandReceipt = {
  accepted: boolean;
  state: string;
  message: string;
  errorCode?: string;
  serverTick: number;
};

/**
 * A room players opened, as the room list (ListPublicMatchesWithOptions, #1266) and PreviewRoom give it: handles only,
 * nicknames come from /player-names. WAITING has one seat taken; PLAYING is full, its `phase` saying how far it is,
 * with `turn` and `score` only while a game is being played. `canJoin` is for this account; a locked room asks its
 * password when `requiresJoinPassword`.
 */
export type RoomRow = {
  roomId: string;
  roomType: "constructed" | "sealed" | "tournament" | string;
  openSeats: number;
  mode?: string | null;
  status?: "WAITING" | "PLAYING" | null;
  phase?: "waiting" | "preparing" | "playing" | "betweenGames" | null;
  bestOf?: number | null;
  openingRule?: string | null;
  setCode?: string | null;
  sealedPacks?: SealedPackChoice[] | null;
  twoPlayerDraft?: boolean;
  /** The sets of a two-player draft's four rounds of packs. */
  draftSets?: string[] | null;
  hostPlayerId?: string | null;
  players?: { handle: string; seat: string; score: number | null; gameWins?: number | null }[];
  /** The game being played now: its number in a best of three, and its turn. */
  gameNumber?: number | null;
  turn?: number | null;
  createdAt?: string | null;
  hasPassword?: boolean;
  canJoin?: boolean;
  requiresJoinPassword?: boolean;
  allowSpectators?: boolean;
  /** This connection may watch the match now (#1275), and must give the room's password to. */
  canSpectate?: boolean;
  requiresSpectatorPassword?: boolean;
};

/** What the room list asks for: constructed (friend) or sealed rooms, drafts or not, waiting or full; a page at a time. */
export type RoomQuery = { mode?: "friend" | "sealed"; twoPlayerDraft?: boolean; status?: "WAITING" | "PLAYING"; limit?: number; cursor?: string };
export type RoomPage = { matches: RoomRow[]; updatedAt: string; nextCursor: string | null };

/** GET /lobby/stats: how many search, play and wait in each way to play, numbers only. Older servers answer 404. */
export type LobbyStats = {
  modes?: Partial<Record<"ranked" | "quick" | "friend" | "sealed" | "practice", { queued?: number; playing?: number; waiting?: number }>>;
  updatedAt?: string;
};

/** One card of the pack in hand. `copyId` names it for this pick only; once this player has picked, the rest are numbered anew. */
export type DraftCard = { copyId: string; cardNo: string; setCode: string; foil: boolean };
export type DraftPick = Omit<DraftCard, "copyId">;
/**
 * What this player sees while drafting: the pack in hand, their own picks and whether the other has picked. Both seats
 * share `pickNumber` (1–52); once `confirmed` the pack waits for the other player, then changes hands.
 */
export type DraftHand = {
  packNumber: number;
  pickInPack: number;
  pickNumber: number;
  picksPerPlayer: number;
  confirmed: boolean;
  opponentConfirmed: boolean;
  /** The most main-deck cards the picks so far can make, in the best three traits. */
  maxMainDeckCount: number;
  cards: DraftCard[];
  picked: DraftPick[];
};

export type SealedSet = { setCode: string; name: string };
/** Mirrors SealedPackChoiceDto: one entry of a custom pack mix. */
export type SealedPackChoice = { setCode: string; count: number };

/** The room an invitation opens, with the choices of a new constructed or sealed room (#1387); constructed when it does not say. */
export type InviteOptions = {
  openingRule?: string;
  bestOf: 1 | 3;
  allowSpectators?: boolean;
  format?: "constructed" | "sealed";
  setCode?: string | null;
  packs?: SealedPackChoice[] | null;
  twoPlayerDraft?: boolean;
  draftSets?: string[] | null;
};

export type PreconstructedDeck = {
  id: string;
  name: string;
  description: string;
  legendCardNo: string;
  championCardNo: string;
  mainDeck: string[];
  runeDeck: string[];
  battlefields: string[];
  /** Legends registered besides the starting one, when a main-deck card allows it (e.g. 妮蔻·完美伪装). */
  additionalLegendCardNos?: string[];
  /** Up to 10 cards registered beside the 40-card main deck in a city-challenge room; other rooms ignore it. */
  sideboard?: string[];
};

export type CardInfo = {
  name: string;
  sub?: string;
  category: string;
  colors: string[];
  cost?: number;
  power?: number;
  /** Printed power cost: this many power, each of any of the card's colours (CN 131.3). */
  powerCost?: number;
  /** Power the card's text may ask its controller to pay, besides the printed cost. */
  runeCosts?: RuneCost[];
  effect?: string;
  /** The effect is a reviewed CN erratum, so it differs from the text printed on the image. */
  errata?: boolean;
  tag?: string;
  image?: string;
  hero?: string;
  limit?: number;
  sort?: number;
  rarity?: CardRarity;
};

export type CardRarity = "common" | "uncommon" | "rare" | "epic" | "showcase";

/** One payment in a card's text, e.g. 待命 {{A}} or an ability's {{红色}}{{红色}}. */
export type RuneCost = {
  use: string;
  /** Each group is `amount` power of any one of `colors`; no colours means any colour ({{A}}). */
  power: { amount: number; colors: string[] }[];
  /** X or "任意数量" costs: `amount` is the least that can be paid. */
  variable?: boolean;
};

/** Mirrors PlayCostQuoteDto in src/Riftbound.Contracts/PlayCostQuote.cs. */
export type PlayCostQuote = {
  isValid: boolean;
  canPay: boolean;
  message: string;
  errorCode?: string;
  cost?: {
    /** The mana the play costs, taxes and reductions included. */
    mana?: number;
    missingMana: number;
    missingPower: number;
    missingExperience: number;
    /** Power of any color the play costs, and power it costs per color ("red": 1). */
    genericPower?: number;
    powerByTrait?: Record<string, number>;
    experience?: number;
    /** Power in the pool, the runes the play recycles included: of any color, and per color. */
    availableRainbowPower?: number;
    availablePowerByTrait?: Record<string, number>;
    /** The ways a reduction can take its power off this cost, by color ("SPELL_POWER_REDUCTION:red:1"). */
    spellPowerReductionChoices?: Choice[];
  };
  /** The play needs targets the quoted command did not name yet. */
  requiresTargetSelection?: boolean;
};

/** GET /ladder and the profile endpoints (#1076). A season is a Beijing-time calendar month, "2026-12". */
export type LadderEntry = { rank: number; playerId: string; displayName?: string; rating: number; tier: string; wins: number; losses: number; avatarCardNo: string | null };
export type Ladder = { season: { id: string; endsAtUtc: string }; entries: LadderEntry[]; me: LadderEntry | null };
export type PlayerProfile = {
  handle: string;
  /** The nickname to show (#1259); the handle itself until the player picks one. */
  displayName: string;
  totalMatches: number;
  wins: number;
  losses: number;
  winRate: number;
  avatarCardNo: string | null;
  rating: number;
  tier: string;
  rank: number | null;
  season: { id: string; wins: number; losses: number; winRate: number };
  /** Wins or losses in a row from the newest match, across modes and seasons; null with no match or after a draw. */
  streak: { won: boolean; count: number } | null;
  /** Every non-voided match by mode, most played first; matches from before modes were recorded have mode "". */
  modes: { mode: string; matches: number; wins: number }[];
  /** This season's rating, oldest first: the season's starting rating, then one point after each ranked match. */
  ratingHistory: { atUtc: string; rating: number }[];
};
/** One finished match from the player's side; results recorded before #1076 have no mode, legends or rating. */
export type PlayerMatch = {
  roomId: string;
  finishedAtUtc: string;
  mode: string | null;
  opponent: string | null;
  myLegendCardNo: string | null;
  opponentLegendCardNo: string | null;
  won: boolean;
  ratingDelta: number | null;
  /** Ranked only (#1099, #1100): how the game ended when the clock decided it, why it moved no rating, and whether an admin voided it. */
  finishReason?: string | null;
  ratingSuppressedReason?: string | null;
  voided?: boolean;
  /** Best-of-three games won, this player's first (#1240); both or neither, and 0 is a real count. */
  myGameWins?: number;
  opponentGameWins?: number;
  /** Only in the player's own paged history (#1268): whether a replay can be read; never for someone else's. */
  replayAvailable?: boolean;
  /** Only in the player's own paged history (#1387): the room's settings, ready to send in an invitation. */
  settings?: InviteOptions | null;
};
/** A finished match's replay (#1268): who sat where (displayName is the handle), this player's seat, and the games. */
export type ReplayDirectory = {
  roomId: string;
  replayId: string;
  mode: string;
  format: string;
  bestOf: number;
  players: { seat: string; playerId: string; displayName: string }[];
  selfSeat: string;
  games: { gameNumber: number; frameCount: number; startKind: "opening" | "resumed" | "skipped" | "unavailable"; winnerSeat: string | null }[];
};
/** One step of a replay as this player saw it (#1244's viewing frame); no board between the games of a series. */
export type ReplayFrame = {
  gameNumber: number;
  phase: "playing" | "gameEnded" | "matchEnded" | "betweenGames";
  wins: Record<string, number> | null;
  snapshot: Snapshot | null;
  events: GameEvent[];
};
export type PlayerLegend = { legendCardNo: string; matches: number; wins: number; winRate: number };
/** The hub's Rating message: this player's change from the ranked game that just ended. */
/** A deck stored on the account (#1096, GameHub.Decks): up to 200 per account; half-built decks are allowed. */
export type AccountDeck = {
  id: string;
  name: string;
  legendCardNo: string;
  championCardNo: string;
  battlefields: string[];
  runeDeck: string[];
  mainDeck: string[];
  sideboard: string[];
  additionalLegendCardNos?: string[] | null;
  updatedAtUtc?: string;
};
export type AccountDecks = { decks: AccountDeck[]; errorCode?: string | null; message?: string | null };
export type SaveDecksResult = AccountDecks & { accepted: boolean };

export type RatingChange = { roomId: string; playerId: string; before: number; after: number; delta: number; tierBefore: string; tierAfter: string; season: string };

/*
 * Small tournaments (TournamentContracts.cs). Enum values come as the server's names: format Swiss or
 * SingleElimination; gameFormat Constructed, ConstructedBestOfThree or Sealed; status Registration, Running or
 * Finished. Times are UTC ISO strings.
 */
export type TournamentSummary = {
  id: string;
  title: string;
  organizer: string;
  format: string;
  gameFormat: string;
  status: string;
  capacity: number;
  entrants: number;
  currentRound: number;
  totalRounds: number;
  createdAt: string;
  finishedAt?: string | null;
  version: number;
  /** Its tables may be watched (#1278). */
  allowSpectators?: boolean;
};
/** A page of 20 at most; `nextCursor` goes back as it is for the next one. */
export type TournamentList = { tournaments: TournamentSummary[]; hasMore?: boolean; nextCursor?: string | null };
/** One table of one round. A bye has no second player; `outcome` is empty until the result is in. */
export type TournamentPairing = {
  round: number;
  table: number;
  firstPlayer?: string | null;
  secondPlayer?: string | null;
  roomId?: string | null;
  arrivalDeadline?: string | null;
  preparationDeadline?: string | null;
  firstEntered: boolean;
  secondEntered: boolean;
  /** Win, Draw, DoubleLoss, Bye, Vacant or Interrupted. */
  outcome?: string | null;
  winner?: string | null;
  /** Played, NoShow, Withdrawal, Disconnect, Bye, Vacant or RecoveryIncompatible. */
  reason?: string | null;
  firstPoints: number;
  secondPoints: number;
  firstGameWins: number;
  secondGameWins: number;
  drawnGames: number;
  /** This connection may watch the table now, in `roomId` (#1278): play has begun and the result is not in. */
  canSpectate?: boolean;
};
/** Win rates are shares of 1 (tournament 409.2–3). */
export type TournamentStanding = {
  entryId: string;
  player: string;
  place: number;
  points: number;
  opponentsMatchWinRate: number;
  gameWinRate: number;
  opponentsGameWinRate: number;
};
/** The room this player may enter now; the four ids together are what JoinTournamentMatch takes. */
export type TournamentMatchTarget = {
  tournamentId: string;
  round: number;
  table: number;
  attempt: number;
  roomId: string;
  opponent?: string | null;
  /** Only for the first way in; it stands unchanged once this player has `entered`. */
  arrivalDeadline?: string | null;
  /** To be ready by, from both players' arrival and again from the end of each game; the server leaves it standing through play. */
  preparationDeadline?: string | null;
  /** This player has been there and is away now: back by then, or the match is lost (#1724). */
  disconnectDeadline?: string | null;
  /** A game of the match has begun; not said until the server has the room loaded. */
  hasStarted?: boolean;
  /** This player has taken their seat there before: `getTournament` reads it off their pairing. */
  entered?: boolean;
};
export type TournamentDetail = {
  tournament: TournamentSummary;
  pairings: TournamentPairing[];
  standings: TournamentStanding[];
  isOrganizer: boolean;
  isRegistered: boolean;
  canStart: boolean;
  /** The organizer may still call it off (registration only); servers without CancelTournament leave it out. */
  canCancel?: boolean;
  myMatch?: TournamentMatchTarget | null;
  /** Players entered and not withdrawn, in the order they entered. */
  entrants?: string[];
};
/** TournamentMatchReady, sent to both players of a table once its room opens. */
export type TournamentMatchReady = {
  tournamentId: string;
  round: number;
  table: number;
  attempt: number;
  roomId: string;
  opponent: string;
  arrivalDeadline: string;
};
