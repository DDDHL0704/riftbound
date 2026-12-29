import { useLayoutEffect, useRef, type CSSProperties, type MouseEvent, type ReactNode } from "react";
import type { ObjectAction } from "../game/actions";
import { MIDSIZE_LARGE } from "../game/art";
import { BLANK_BATTLEFIELD, cardInfo, COLOR_HEX } from "../game/cards";
import { conquestText, scoredBy as scoredByOf, type Conquest } from "../game/conquest";
import { fieldMight, type FieldMight } from "../game/fieldMight";
import type { GameObject, MatchClock, RankedClock, SnapshotPlayer, TableBattlefield } from "../game/types";
import { holdToRead, type HoverHandler } from "./Card";
import { Art } from "./Art";
import { usePointsComing } from "./fx/conquer/score";
import { PlayerTime } from "./table/Clock";

/** `still`: drawn in place at once, without gliding over from where the object was before (see Battlefield). */
export type RenderObject = (id: string, size?: "board" | "hand" | "hero" | "mini" | "rune", opts?: { peek?: boolean; still?: boolean }) => ReactNode;

/** A card's height for a width of 1 (--card-ratio): what one lying down takes of its row. */
const CARD_RATIO = 1.398;

/** Which public pile is open; its cards are read from the live snapshot. */
export type ZoneView = { title: string; playerId: string; zone: "graveyard" | "banished" } | null;

/**
 * A row that never grows past its own width: once its cards no longer fit side by side, each card
 * tucks under its left neighbour just enough to fit (at most most of a card, so every card stays
 * clickable). `--crowd-over` is how much of a card the next one then covers: its numbers keep clear of that.
 */
export function Crowd({ className, style, children }: { className: string; style?: CSSProperties; children: ReactNode }) {
  const ref = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const el = ref.current;
    if (!el) return;
    const cards = () => [...el.children].filter((c): c is HTMLElement => c instanceof HTMLElement && c.classList.contains("obj"));
    const fit = () => {
      const all = cards();
      let shift = 0;
      let gap = 0;
      if (all.length > 1) {
        // Exhausted cards lie sideways and are wider, so add up each card's own width.
        const widths = all.map((c) => c.offsetWidth);
        gap = parseFloat(getComputedStyle(el).columnGap) || 0;
        const need = widths.reduce((a, w) => a + w, 0) + (all.length - 1) * gap;
        shift = Math.min(Math.min(...widths) * 0.8 + gap, Math.max(0, (need - el.clientWidth) / (all.length - 1)));
      }
      el.style.setProperty("--crowd-shift", `${shift}px`);
      el.style.setProperty("--crowd-over", `${Math.max(0, shift - gap)}px`);
    };
    // Re-fit when the row resizes, a card comes or goes, or a card turns sideways.
    const ro = new ResizeObserver(fit);
    const watch = () => {
      ro.disconnect();
      ro.observe(el);
      cards().forEach((c) => ro.observe(c));
    };
    watch();
    const mo = new MutationObserver(watch);
    mo.observe(el, { childList: true });
    return () => {
      ro.disconnect();
      mo.disconnect();
    };
  }, []);
  return (
    <div ref={ref} className={`${className} crowd`} style={style}>
      {children}
    </div>
  );
}

/** Each side's thinking time sits next to its score, between the score and the track. The side in `point` wins with its next point: it stays lit. */
export function ScoreSpine({
  me,
  opp,
  goal,
  point,
  clock,
  ranked,
}: {
  me: SnapshotPlayer;
  opp?: SnapshotPlayer;
  goal: number;
  point: string[];
  clock?: MatchClock | null;
  ranked?: RankedClock | null;
}) {
  const [mine, theirs] = [me, opp].map((p) => Boolean(p && point.includes(p.id)));
  // Light that is on its way brings the point (fx/conquer): the numbers, the notches and the glow wait for it, and what is said does not.
  const [myComing, theirComing] = [usePointsComing(me.id), usePointsComing(opp?.id)];
  const [myScore, theirScore] = [me.score - myComing, (opp?.score ?? 0) - theirComing];
  const next = mine && theirs ? "；谁再得 1 分谁赢" : mine ? "；你再得 1 分就赢" : theirs ? "；对手再得 1 分就赢" : "";
  // Two players level at the goal have both got there, and neither has won.
  const race = Math.max(me.score, opp?.score ?? 0) < goal ? `，先到 ${goal} 分获胜` : "";
  const notches = Array.from({ length: goal }, (_, i) => i + 1);
  return (
    <div
      className={`spine${mine && !myComing ? " is-point-me" : ""}${theirs && !theirComing ? " is-point-opp" : ""}`}
      aria-label={`比分：你 ${me.score}，对手 ${opp?.score ?? 0}${race}${next}`}
    >
      <div className="spine__score spine__score--opp" data-oid={`score:${opp?.id}`}>
        {theirScore}
      </div>
      <PlayerTime clock={clock} ranked={ranked} playerId={opp?.id} className="spine__time spine__time--opp" label="对手用时" />
      <div className="spine__track">
        <div className="spine__half spine__half--opp">
          {notches.map((n) => (
            <span key={n} className={`spine__notch${theirScore >= n ? " is-on" : ""}`} />
          ))}
        </div>
        <div className="spine__goal" title={`${goal} 分获胜`}>
          {goal}
        </div>
        <div className="spine__half spine__half--me">
          {notches.map((n) => (
            <span key={n} className={`spine__notch${myScore >= n ? " is-on" : ""}`} />
          ))}
        </div>
      </div>
      <PlayerTime clock={clock} ranked={ranked} playerId={me.id} className="spine__time spine__time--me" label="你的用时" />
      <div className="spine__score spine__score--me" data-oid={`score:${me.id}`}>
        {myScore}
      </div>
    </div>
  );
}

export function OpponentHand({ player }: { player: SnapshotPlayer }) {
  const n = player.zones.handHidden + player.zones.hand.length;
  return (
    <div className="opp-hand" aria-label={`对手手牌 ${n} 张`} data-hand={player.id}>
      {Array.from({ length: n }, (_, i) => (
        <span key={i} className="opp-hand__card" style={{ transform: `rotate(${(i - (n - 1) / 2) * -3}deg)` }} />
      ))}
      <span className="opp-hand__count">{n}</span>
    </div>
  );
}

/** The cards beside a player's base: every legend (there may be more than one, 妮蔻), then the chosen champion. */
const heroesOf = ({ zones }: SnapshotPlayer) => [...zones.legendZone, ...zones.championZone];

type HeroActsProps = { heroActions: (id: string) => ObjectAction[]; onHeroAction: (action: ObjectAction) => void };

function HeroActs({ id, heroActions, onHeroAction }: HeroActsProps & { id: string }) {
  return (
    <div className="hero__acts">
      {heroActions(id).map((a) => (
        <button
          key={a.key}
          className="hero__act"
          onClick={(e) => {
            e.stopPropagation();
            onHeroAction(a);
          }}
          title={a.label}
        >
          <span>{a.cmdType === "PLAY_CARD" ? "打出英雄" : a.label}</span>
          {a.detail && <i>{a.detail}</i>}
        </button>
      ))}
    </div>
  );
}

/**
 * What the heroes can do, in the hand's row instead of beside each card (useActsInHandRow): one row, in the order of the
 * cards. One without anything to do keeps its card's width while there is room, so that the next one's begin under theirs.
 */
export function HeroActsRow({ player, ...acts }: HeroActsProps & { player: SnapshotPlayer }) {
  const heroes = heroesOf(player);
  while (heroes.length && !acts.heroActions(heroes[heroes.length - 1]).length) heroes.pop();
  if (!heroes.length) return null;
  return (
    <div className="hand-row__acts">
      {heroes.map((id) => (
        <HeroActs key={id} id={id} {...acts} />
      ))}
    </div>
  );
}

type SideProps = HeroActsProps & {
  player: SnapshotPlayer;
  side: "me" | "opp";
  render: RenderObject;
  onZone: (ids: string[]) => (e: MouseEvent) => void;
  legal: Map<string, string>;
  onOpenZone: (zone: ZoneView) => void;
  /** The heroes' buttons are not here but in the hand's row (HeroActsRow). */
  actsInHandRow?: boolean;
  runeBar?: ReactNode;
  onOpenDeck?: () => void;
};

export function Side({ player, side, render, onZone, legal, onOpenZone, heroActions, onHeroAction, actsInHandRow, runeBar, onOpenDeck }: SideProps) {
  const z = player.zones;
  const units = z.baseCards.filter((id) => !player.objects[id]?.attachedToObjectId);
  const pool = player.runePool;
  const baseLegal = legal.has(`BASE:${player.id}`) || (legal.has("BASE") && side === "me");
  const traits = Object.entries(pool.powerByTrait || {}).filter(([, v]) => v > 0);
  // A card the prompt lets this page's player use from a pile, the other player's too (卡洛克斯).
  const liveIn = (ids: string[]) => ids.some((id) => heroActions(id).length > 0);
  return (
    <section className={`side side--${side}`} aria-label={side === "me" ? "你的区域" : "对手区域"}>
      <div className="heroes">
        {heroesOf(player).map((id) => (
          <div className="hero" key={id}>
            {render(id, "hero")}
            {side === "me" && !actsInHandRow && heroActions(id).length > 0 && <HeroActs id={id} heroActions={heroActions} onHeroAction={onHeroAction} />}
          </div>
        ))}
      </div>

      <div className={`base${baseLegal ? " is-legal" : ""}`} onClick={onZone(["BASE", `BASE:${player.id}`])} data-drop="BASE" data-drop-owner={player.id} aria-label="基地">
        <Crowd className="base__units">
          {units.map((id) => render(id))}
        </Crowd>
      </div>

      <div className="runezone" aria-label="符文">
        {runeBar}
        <Crowd className="runes" style={{ ["--n" as string]: z.baseRunes.length }}>{z.baseRunes.map((id) => render(id, "rune"))}</Crowd>
        <div className="pool" title="场上的符文，和符文池里本回合可用的法力与符能">
          <span className="pool__runes">
            <b>{z.baseRunes.length}</b> 符文
          </span>
          <span className="pool__mana">
            <b>{pool.mana}</b> 法力
          </span>
          <span className="pool__power">
            <b>{pool.power}</b> 符能
            {traits.map(([t, v]) => (
              <i key={t} className="pool__trait" style={{ background: COLOR_HEX[t] ?? COLOR_HEX.colorless }} title={`${t} ${v}`} />
            ))}
          </span>
        </div>
      </div>

      <div className="piles">
        <Pile id={`deck:${player.id}`} label="牌库" count={z.mainDeckCount} onOpen={onOpenDeck} />
        <Pile id={`runes:${player.id}`} label="符文库" count={z.runeDeckCount} rune />
        <div className="piles__meta">
          <button
            className={`piles__link${liveIn(z.graveyard) ? " piles__link--live" : ""}`}
            disabled={!z.graveyard.length}
            data-pile={`graveyard:${player.id}`}
            onClick={(e) => {
              e.stopPropagation();
              onOpenZone({ title: `${side === "me" ? "我的" : "对手的"}废牌堆`, playerId: player.id, zone: "graveyard" });
            }}
          >
            废牌 <b>{z.graveyard.length}</b>
            {liveIn(z.graveyard) && <i> 可用</i>}
          </button>
          {z.banished.length > 0 && (
            <button
              className={`piles__link${liveIn(z.banished) ? " piles__link--live" : ""}`}
              data-pile={`banished:${player.id}`}
              onClick={(e) => {
                e.stopPropagation();
                onOpenZone({ title: `${side === "me" ? "我的" : "对手的"}放逐区`, playerId: player.id, zone: "banished" });
              }}
            >
              放逐 <b>{z.banished.length}</b>
              {liveIn(z.banished) && <i> 可用</i>}
            </button>
          )}
          {player.experience > 0 && (
            <span>
              经验 <b>{player.experience}</b>
            </span>
          )}
        </div>
      </div>
    </section>
  );
}

function Pile({ id, label, count, rune, onOpen }: { id: string; label: string; count: number; rune?: boolean; onOpen?: () => void }) {
  const className = `pile${rune ? " pile--rune" : ""}${count === 0 ? " pile--empty" : ""}${onOpen ? " pile--open" : ""}`;
  const body = (
    <>
      <span className="pile__stack" aria-hidden />
      <span className="pile__count">{count}</span>
      <span className="pile__label">{label}</span>
    </>
  );
  // The viewer's own main deck opens the registered list (and what is still in the deck).
  return onOpen ? (
    <button
      className={className}
      data-pile={id}
      title={`${label} ${count} 张 · 查看卡组`}
      onClick={(e) => {
        e.stopPropagation();
        onOpen();
      }}
    >
      {body}
    </button>
  ) : (
    <div className={className} data-pile={id} title={`${label} ${count} 张`}>
      {body}
    </div>
  );
}

type BattlefieldProps = {
  bf: TableBattlefield;
  meId: string;
  oppId?: string;
  objects: Record<string, GameObject>;
  render: RenderObject;
  onZone: (ids: string[]) => (e: MouseEvent) => void;
  legal: Map<string, string>;
  hover: HoverHandler;
  related: boolean;
  /** Picked in a card choice, or the same battlefield is under the pointer in the decision box. */
  mark?: "picked" | "linked" | null;
  /** Something waits on the chain, so a battle here may still change before damage. */
  chainPending?: boolean;
  /** What each unit deals in the battle here, while that is being assigned. */
  damagePool?: Record<string, number>;
  /** The viewer is about to conquer this battlefield, and what that brings. */
  conquest?: Conquest | null;
  /** A spell duel is on here: who holds focus. */
  focus?: "me" | "opp" | null;
  /** The viewer may pass focus now: the button sits on the battlefield the duel is about. */
  passFocus?: (() => void) | null;
  pending?: boolean;
};

/**
 * One line on the battlefield card for what resolves here next: the viewer's conquest and, in a spell duel, who holds
 * focus, or the button to pass it when it is the viewer's.
 */
function FieldNote({
  conquest,
  source,
  focus,
  passFocus,
  pending,
}: Pick<BattlefieldProps, "conquest" | "focus" | "passFocus" | "pending"> & { source: string | null }) {
  if (!conquest && !focus && !passFocus) return null;
  return (
    <div className="field__note">
      {conquest && (
        <span
          className={`field__tip field__tip--me${conquest.kind === "score" || conquest.kind === "win" ? "" : " is-muted"}`}
          title={conquest.kind === "draw" && !source ? "最后一分只有在本回合每个战场都得过分后，才能靠征服拿到" : undefined}
        >
          {conquestText(conquest, source)}
        </span>
      )}
      {passFocus ? (
        <button
          className="btn btn--small btn--primary field__pass"
          disabled={pending}
          onClick={(e) => {
            e.stopPropagation();
            passFocus();
          }}
        >
          让过焦点
        </button>
      ) : (
        focus && <span className={`field__tip field__tip--${focus}`}>{focus === "me" ? "你持有焦点" : "对手持有焦点"}</span>
      )}
    </div>
  );
}

/** One sentence for the might totals' tooltip: the battle forecast while there is one. */
function mightTitle(might: FieldMight) {
  const fc = might.forecast;
  const totals = `合计战力：对手 ${might.opp}，你 ${might.me}`;
  if (!fc) return totals;
  const who = (s: "me" | "opp") => (s === "me" ? "你" : "对手");
  // The side that does not end up with the battlefield (either side when nobody does).
  const loser = fc.holder === fc.attacker ? (fc.attacker === "me" ? "opp" : "me") : fc.attacker;
  const outcome =
    fc.holder === null
      ? "双方单位全部阵亡，战场无人控制"
      : fc.holder === fc.attacker
        ? `${who(loser)}的单位全部阵亡，${who(fc.holder)}拿下此战场`
        : `${who(loser)}的单位${fc.wiped[loser] ? "全部阵亡" : "被召回"}，${who(fc.holder)}守住此战场`;
  return `${totals}。预估${outcome}；伤害由对方分配${fc.unsure ? "，待命牌或结算链上的效果仍可能改变结果" : ""}`;
}

/** Each side's total might, in the card's corner facing that side's units; in a battle, who ends up with it and who is wiped out. */
function MightTotals({ might }: { might: FieldMight }) {
  const fc = might.forecast;
  const title = mightTitle(might);
  return (
    <>
      {(["opp", "me"] as const).map((side) => (
        <span
          key={side}
          className={[
            "field__might",
            `field__might--${side}`,
            fc ? "is-battle" : "",
            fc?.holder === side ? "is-hold" : "",
            fc?.wiped[side] ? "is-out" : "",
            fc?.unsure ? "is-unsure" : "",
          ].filter(Boolean).join(" ")}
          title={title}
        >
          {/* Keyed by the value so a change replays the pop. */}
          <b key={might[side]}>{might[side]}</b>
        </span>
      ))}
    </>
  );
}

export function Battlefield(props: BattlefieldProps) {
  const { bf, meId, oppId, objects, render, onZone, legal, hover, related, mark, chainPending, damagePool } = props;
  const info = cardInfo(bf.cardNo);
  const mine = bf.unitsBySide[meId] ?? [];
  const theirs = oppId ? bf.unitsBySide[oppId] ?? [] : [];
  const owner = bf.controllerId === meId ? "me" : bf.controllerId ? "opp" : "none";
  const isLegal = mark !== "picked" && (legal.has(bf.battlefieldObjectId) || legal.has(`BATTLEFIELD:${bf.battlefieldObjectId}`));
  const status = bf.contested ? "争夺中" : owner === "me" ? "你控制" : owner === "opp" ? "对手控制" : "无人控制";
  const scoredBy = scoredByOf(bf);
  // Standby slots: the owner sees which card is there, everyone else only a face-down card.
  const slots = bf.standbySlots ?? [];
  const mySlots = slots.filter((s) => s.sidePlayerId === meId || s.controllerId === meId);
  const theirSlots = slots.filter((s) => !mySlots.includes(s));
  // Face-up cards that stay here on their own, neither a unit nor attached to one (中娅沙漏 revealed from standby,
  // a 夜之锋刃 left behind): drawn in their controller's row after the units.
  const placed = new Set<string>([...Object.values(bf.unitsBySide).flat(), ...slots.flatMap((s) => (s.objectId ? [s.objectId] : []))]);
  const loose = Object.values(objects).filter(
    (o) =>
      o.location?.zone === "BATTLEFIELD" &&
      o.location.zoneKind !== "battlefield-site" &&
      o.location.battlefieldObjectId === bf.battlefieldObjectId &&
      o.objectId !== bf.battlefieldObjectId &&
      !o.attachedToObjectId &&
      !o.isFaceDown &&
      !placed.has(o.objectId),
  );
  const might = fieldMight(bf, objects, meId, oppId, chainPending, damagePool);
  // The battlefield itself can be the source (a delay on scoring it): name it by its card.
  const conquestSource =
    [
      ...new Set(
        (props.conquest?.sourceIds ?? [])
          .map((id) => (id === bf.battlefieldObjectId ? info?.name : cardInfo(objects[id]?.cardNo)?.name))
          .filter(Boolean),
      ),
    ].join("、") || null;
  const looseOf = (mineSide: boolean) => loose.filter((o) => ((o.controllerId ?? o.ownerId) === meId) === mineSide).map((o) => o.objectId);
  const rows = { opp: [...theirs, ...looseOf(false)], me: [...mine, ...looseOf(true)] };
  // How wide the fuller row is, in upright cards and gaps: on a wide table the units are sized to lie side by side.
  const upright = (ids: string[]) => ids.reduce((n, id) => n + (objects[id]?.isExhausted ? CARD_RATIO : 1), 0);
  const fuller = upright(rows.opp) > upright(rows.me) ? rows.opp : rows.me;
  const renderSlot = (s: (typeof slots)[number]) =>
    s.objectId && objects[s.objectId] ? (
      // Still: a card placed from the hand used to glide over with the hand's shared layout animation and was missing
      // from its slot while it did (the hand re-lays out at the same time); it now shows in the slot at once.
      render(s.objectId, "board", { peek: s.sidePlayerId === meId || s.controllerId === meId, still: true })
    ) : (
      <div className="standby-hidden" key={s.slotId} data-slot={s.slotId} title="对手的待命牌">
        <span className="card__back" />
        <span className="card__ribbon card__ribbon--opp">待命</span>
      </div>
    );
  return (
    <section
      className={`field field--${owner}${bf.contested ? " field--contested" : ""}${isLegal ? " is-legal" : ""}${mark ? ` is-${mark}` : ""}${related ? " field--focus" : ""}`}
      onClick={onZone([bf.battlefieldObjectId, `BATTLEFIELD:${bf.battlefieldObjectId}`])}
      data-oid={bf.battlefieldObjectId}
      data-drop={`BATTLEFIELD:${bf.battlefieldObjectId}`}
      aria-label={`战场 ${info?.name ?? ""}，${status}`}
      style={{ "--row-cards": Math.max(1, upright(fuller)), "--row-gaps": Math.max(0, fuller.length - 1) } as CSSProperties}
    >
      <Crowd className="field__row field__row--opp">{rows.opp.map((id) => render(id))}</Crowd>
      <div className="field__mid">
        {theirSlots.length > 0 && <div className="field__standby field__standby--opp">{theirSlots.map(renderSlot)}</div>}
        <div className="field__cardwrap">
          {/* A blank battlefield has no art or text: the field itself is the place, outlined where a card would be. */}
          {bf.cardNo === BLANK_BATTLEFIELD ? (
            <div className="field__card field__card--blank" />
          ) : (
            <div
              className="field__card"
              onMouseEnter={(e) => hover(bf.cardNo ?? null, objects[bf.battlefieldObjectId], e.currentTarget)}
              onMouseLeave={() => hover(null)}
              {...holdToRead(bf.cardNo, objects[bf.battlefieldObjectId])}
            >
              {info?.image ? (
                <Art src={info.image} className="field__art" large={MIDSIZE_LARGE} fallback={<span className="field__fallback">{info?.name ?? bf.cardNo}</span>} />
              ) : (
                <span className="field__fallback">{info?.name ?? bf.cardNo}</span>
              )}
            </div>
          )}
          {/* Scored here this turn: a +1 on that player's edge of the card (theirs above, yours below). */}
          {scoredBy.includes(oppId ?? "") && <span className="field__scored field__scored--opp" title="对手本回合已在此得分">+1</span>}
          {scoredBy.includes(meId) && <span className="field__scored field__scored--me" title="你本回合已在此得分">+1</span>}
          {might && <MightTotals might={might} />}
          <FieldNote
            conquest={props.conquest}
            source={conquestSource}
            focus={props.focus}
            passFocus={props.passFocus}
            pending={props.pending}
          />
        </div>
        {mySlots.length > 0 && <div className="field__standby field__standby--me">{mySlots.map(renderSlot)}</div>}
      </div>
      <Crowd className="field__row field__row--me">{rows.me.map((id) => render(id))}</Crowd>
    </section>
  );
}
