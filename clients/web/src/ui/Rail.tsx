import { useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { createPortal } from "react-dom";
import { motion } from "motion/react";
import { OPENING_HINT, openingTag, type OpeningRule } from "../game/opening";
import { client, type ClientState } from "../net/client";
import { cardName, choiceCardNo, nameObjectIds, paymentChoiceLabel } from "../game/cards";
import { choiceObjectIds, enabledCandidate, isRecycle, isTap } from "../game/actions";
import { fillByIndex, suggestCombat, suggestEffect, type Assignment, type Required } from "../game/decisions";
import type { Choice, GameObject, Prompt, Snapshot } from "../game/types";
import { needsLayout, plainDecline, ruleChoiceParts, ruleChoiceTitle, wayOut } from "../game/ruleChoice";
import { RuleChoiceBody } from "./table/RuleChoice";
import { aimQuantity, answerRound, followedQuantity, forgetQuantity, halfFor, quantityChoice, quantityWords, type QuantityChoice } from "../game/quantity";
import { Card, EffectText, holdToRead, type HoverHandler } from "./Card";
import { TEMPO_ACTIONS } from "./Overlay";
import { MatchTime } from "./table/Clock";
import { cardInfo } from "../game/cards";
import { guideSeen, SettingsPanel, TableGuide } from "./Guide";
import { ReportPanel } from "./Account";
import { Cheatsheet } from "./Cheatsheet";
import { touchPointer, useFullscreen } from "./table/hooks";
import { pressed, SHORTCUTS, typing, useShortcutLayer } from "./table/shortcuts";
import { CardSearch, PinnedCard } from "./table/CardSearch";
import { canRequestRewind, RewindPicker, RewindRequestBar } from "./Rewind";
import { practiceHandle, usePractice } from "../ai/practice";
import type { CardChoice } from "./table/cardChoice";
import type { PointedLink } from "./table/hooks";
import { useFollow } from "./useFollow";
import { ChatBox } from "./Danmaku";
import type { ChatDraft } from "./useChatDraft";
import { RoomCode } from "./RoomCode";
import { useRailFold } from "./table/railFold";
import { actionOf, LogIcon } from "./LogIcon";
import { itemised, LogText, PaymentText, RevealedCards } from "./LogLine";
import { useDisplayName, useNameOf } from "./Name";
import { handleIn, renameIn } from "../game/logNames";

type RailProps = {
  state: ClientState;
  snapshot: Snapshot;
  prompt: Prompt | null;
  objects: Record<string, GameObject>;
  onHover: HoverHandler;
  /** Cards an effect makes the player play from outside the table, with their play controls. */
  plays?: ReactNode;
  /** The card choice of this prompt; the table shares its selection with the board. */
  cardChoice?: CardChoice | null;
  /** Every card on offer is out on the table: the box waits at the edge to keep them clickable. */
  choiceOnTable?: boolean;
  /** Numbers for offered cards that look alike, the same on the board. */
  badges?: Map<string, number>;
  link?: PointedLink;
};

/**
 * A rule choice midway through an action arrives as a payment; its own label says what is being chosen, unless the
 * kind of choice has plainer words of its own.
 */
function ruleChoiceLabel(prompt: Prompt | null, kind: string | null | undefined, objects: Record<string, GameObject>): ReturnType<typeof ruleChoiceTitle> {
  const pay = enabledCandidate(prompt, "PAY_COST");
  if (pay?.metadata?.paymentWindow !== "RULE_REPLACEMENT" || !pay.label) return undefined;
  const choices = pay.selectionSteps?.[0]?.choices ?? [];
  const t = ruleChoiceTitle(kind, prompt?.reason ?? undefined, objects, choices) ?? { title: pay.label };
  // A note that only repeats a button (支付 1 紫色符能，以此抽一张牌, once the pool can pay it) is left out.
  return t.note && choices.some((c) => c.label === t.note) ? { ...t, note: undefined } : t;
}

/**
 * Prompt messages that only restate the title ("请提交战斗伤害分配" under 分配战斗伤害, "当前玩家可让过优先行动权",
 * "请选择要处理的卡牌") are left out; a message with its own content stays, even when it starts with 请
 * ("请选择 1 张手牌弃置，随后抽 1 张牌。" is the only place that says the card is discarded).
 */
function ownWords(message?: string) {
  return message && !/^(当前玩家|请(提交|选择要处理的|选择服务端允许的|为争夺战场))/.test(message) ? message : undefined;
}

/** What a card choice asks, by its window: the server titles them all 选择卡牌. */
const CHOICE_TITLE: Record<string, string> = {
  INSIGHT: "洞察",
  INSIGHT_ORDER: "洞察 · 放回顺序",
  S5_OPENING_INSIGHT: "后手洞察",
  TRIGGER_CONFIRMATION: "选择目标",
  UNIT_EVENT_MODE_CONFIRMATION: "选择效果",
  TRIGGER_COST_CONFIRMATION: "是否发动",
  TRIGGER_OPTIONAL_CONFIRMATION: "是否发动",
};

/** A choice naming something on the table (a battlefield, a unit) reads as that card; a base as 基地. */
function choiceText(c: Choice, objects: Record<string, GameObject>) {
  if (c.id === "BASE" || c.id.startsWith("BASE:")) return "基地";
  // The server's label says what the option does (恢复 X, 抵挡伤害（剩余 2 点）); only a bare card number or
  // object id is swapped for the card's name.
  const cardNumber = /^[A-Z]{2,4}·\S+$/.test(c.label);
  if (c.label && c.label !== c.id && !objects[c.label] && !cardNumber) return nameObjectIds(c.label, objects);
  const o = [...(c.objectIds ?? []), c.id, c.id.split(":").pop() ?? ""].map((id) => objects[id]).find((x) => x?.cardNo);
  return o ? cardName(o.cardNo) : cardNumber ? cardName(c.label) : c.label;
}

/** A card's name that previews the card on hover (see the delegated listener in Table). */
function Named({ id, objects, fallback }: { id: string; objects: Record<string, GameObject>; fallback?: string }) {
  const o = objects[id];
  return o?.cardNo ? (
    <span className="cardref" data-card-no={o.cardNo} data-object-id={id}>
      {cardName(o.cardNo)}
    </span>
  ) : (
    <>{fallback ?? id}</>
  );
}


export function Rail({ state, snapshot, prompt, objects, onHover, plays, cardChoice, choiceOnTable, badges, link }: RailProps) {
  const meId = state.handle;
  const view = prompt?.view;
  const type = view?.type ?? "WAIT";
  const myTurn = (snapshot.timing.turnPlayerId || snapshot.activePlayerId) === meId;
  const actionable = Boolean(prompt?.actionable);
  // A card choice names the card whose effect asks it, and what it asks.
  const choiceMd = (type === "CARD_CHOICE" || type === "HAND_CHOICE") && cardChoice ? cardChoice.cand.metadata : undefined;
  const choiceTitle = choiceMd ? CHOICE_TITLE[String(choiceMd.choiceWindow ?? "")] : undefined;
  const choiceSource = choiceMd?.sourceObjectId ? objects[String(choiceMd.sourceObjectId)] : undefined;
  // A number asked midway through an effect: the server's sentence says what it is for.
  const quantity = actionable ? quantityChoice(prompt) : null;
  const quantityText = quantity ? quantityWords(prompt?.reason) : null;
  const ruleKind = snapshot.timing.pendingPayment?.choiceKind;
  const rule = ruleChoiceLabel(prompt, ruleKind, objects);
  // Asked while the top of the chain resolves: that card is the one asking.
  const ruleTop = rule?.stack ? snapshot.stack[snapshot.stack.length - 1] : undefined;
  const ruleSource = ruleTop?.sourceObjectId
    ? objects[ruleTop.sourceObjectId] ?? (ruleTop.cardNo ? ({ objectId: ruleTop.sourceObjectId, cardNo: ruleTop.cardNo } as GameObject) : undefined)
    : objects[rule?.source ?? ""];
  const [confirmSurrender, setConfirmSurrender] = useState(false);
  const surrender = useRef<HTMLButtonElement>(null);
  const cancelSurrender = () => {
    setConfirmSurrender(false);
    // Confirmation replaces the opener, so focus it once React has put it back.
    requestAnimationFrame(() => surrender.current?.focus({ preventScroll: true }));
  };
  useShortcutLayer(confirmSurrender && snapshot.timing.roomStatus === "IN_PROGRESS", cancelSurrender);
  // The tour opens once per browser on the first table; both can be reopened from the footer.
  // It waits until the opening hands are settled, so it never covers the mulligan.
  const [panel, setPanel] = useState<"settings" | "guide" | "settings-guide" | "rewind" | "help" | "search" | "report" | null>(null);
  const settingsOpen = panel === "settings" || panel === "settings-guide";
  const canRewind = canRequestRewind(snapshot, prompt);
  useShortcutLayer(panel === "rewind" && canRewind, () => setPanel(null));
  const watchers = state.spectators && state.spectators.roomId.toUpperCase() === state.roomId.toUpperCase() ? state.spectators.count : 0;
  const [pinned, setPinned] = useState<string | null>(null);
  const toured = useRef(guideSeen());
  useEffect(() => {
    if (toured.current || panel || type === "MULLIGAN" || snapshot.timing.phase === "MULLIGAN" || snapshot.timing.roomStatus !== "IN_PROGRESS") return;
    toured.current = true;
    setPanel("guide");
  }, [panel, type, snapshot.timing.phase, snapshot.timing.roomStatus]);
  // "?" opens the cheat sheet and ⌘K / Ctrl+K or "/" the card search. Each closes itself.
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.repeat || e.altKey || typing(e)) return;
      const open = pressed(e, SHORTCUTS.search) ? "search" : !e.metaKey && !e.ctrlKey && pressed(e, SHORTCUTS.help) ? "help" : null;
      if (!open) return;
      // Ctrl+K and "/" also reach the browser's own search otherwise.
      e.preventDefault();
      setPanel(open);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);
  const fullscreen = useFullscreen();
  const [folded, setFolded] = useRailFold();
  // The tour points at the rail, so it opens it (as pinning a card does, below).
  useEffect(() => {
    if (panel === "guide") setFolded(false);
  }, [panel, setFolded]);
  useEffect(() => {
    const unfold = () => setFolded(false);
    addEventListener("rb:open-chat", unfold);
    return () => removeEventListener("rb:open-chat", unfold);
  }, [setFolded]);

  return (
    <aside className={`rail${folded ? " is-folded" : ""}`} onClick={(e) => e.stopPropagation()}>
      {/* Folded, the rail is this strip; it lights up like the head when the player is to act. */}
      <button
        className={`rail__strip${actionable ? " is-active" : ""}`}
        onClick={() => setFolded(false)}
        aria-label="展开右栏"
        title={`展开右栏（${SHORTCUTS.rail.label}）`}
      >
        <svg viewBox="0 0 16 16" width="15" height="15" aria-hidden fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round">
          <path d="M8.5 3.5L4 8l4.5 4.5M12.5 3.5L8 8l4.5 4.5" />
        </svg>
      </button>
      <header className={`rail__head${actionable ? " is-active" : ""}`}>
        <div className="rail__tools">
          <button
            className="rail__tool"
            onClick={() => setPanel(panel === "search" ? null : "search")}
            aria-expanded={panel === "search"}
            aria-label={SHORTCUTS.search.does}
            title={`${SHORTCUTS.search.does}（${SHORTCUTS.search.label}）`}
          >
            <svg viewBox="0 0 16 16" width="15" height="15" aria-hidden fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round">
              <circle cx="7" cy="7" r="4.5" />
              <path d="M10.4 10.4L14 14" />
            </svg>
          </button>
          <button
            className="rail__tool"
            onClick={() => setPanel(panel === "help" ? null : "help")}
            aria-expanded={panel === "help"}
            aria-label={SHORTCUTS.help.does}
            title={`${SHORTCUTS.help.does}（${SHORTCUTS.help.label}）`}
          >
            ?
          </button>
          {fullscreen.supported && (
            <button className="rail__tool" onClick={fullscreen.toggle} aria-label={fullscreen.on ? "退出全屏" : "全屏"} title={fullscreen.on ? "退出全屏" : "全屏"}>
              <svg viewBox="0 0 16 16" width="15" height="15" aria-hidden fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round">
                {fullscreen.on ? (
                  <path d="M6 2.5V6H2.5M10 2.5V6h3.5M6 13.5V10H2.5M10 13.5V10h3.5" />
                ) : (
                  <path d="M2.5 6V2.5H6M13.5 6V2.5H10M2.5 10v3.5H6M13.5 10v3.5H10" />
                )}
              </svg>
            </button>
          )}
          <button className="rail__tool" onClick={() => setFolded(true)} aria-label="收起右栏" title={`收起右栏（${SHORTCUTS.rail.label}）`}>
            <svg viewBox="0 0 16 16" width="15" height="15" aria-hidden fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round">
              <path d="M7.5 3.5L12 8l-4.5 4.5M3.5 3.5L8 8l-4.5 4.5" />
            </svg>
          </button>
        </div>
        <p className="rail__turn">
          <MatchTime clock={snapshot.clock} className="rail__clock" />
          第 {snapshot.turnNumber} 回合，{myTurn ? "你的回合" : "对手回合"}
          {openingTag(snapshot.openingRule) && (
            <span title={OPENING_HINT[snapshot.openingRule as OpeningRule]}> · {openingTag(snapshot.openingRule)}</span>
          )}
        </p>
        {/* What to do now. A decision box says it itself; while the opponent acts, the dock beside the hand says so. */}
        {(actionable || type === "MATCH_RESULT") && <h2 className="rail__title">{quantityText?.title ?? rule?.title ?? view?.title ?? "行动"}</h2>}
      </header>

      {pinned && <PinnedCard cardNo={pinned} onUnpin={() => setPinned(null)} />}

      <DecisionBox
        key={prompt?.promptId ?? "none"}
        // Damage is assigned on the cards themselves, and cards on offer that lie on the table can be picked there, so
        // those boxes wait at the board's edge instead of covering the cards. So does a number for a unit on the table.
        side={
          type === "ASSIGN_COMBAT_DAMAGE" ||
          Boolean(enabledCandidate(prompt, "ASSIGN_EFFECT_DAMAGE")) ||
          Boolean(choiceOnTable) ||
          Boolean(quantity && objects[quantity.purpose])
        }
        title={actionable ? quantityText?.title ?? rule?.title ?? choiceTitle ?? view?.title ?? "行动" : "等待对手"}
        source={actionable ? (quantity ? objects[quantity.source] ?? ruleSource : choiceSource ?? ruleSource) : undefined}
        message={quantityText ? quantityText.note : !actionable ? undefined : rule ? rule.note : ownWords(view?.message || prompt?.reason)}
      >
        <RewindRequestBar snapshot={snapshot} prompt={prompt} meId={meId} />
        {plays}
        {/* Battles usually come from the start-battle prompt, but the server may also offer one as a main action. */}
        {enabledCandidate(prompt, "DECLARE_BATTLE") && <BattlePanel prompt={prompt} objects={objects} />}
        {type === "ASSIGN_COMBAT_DAMAGE" && <DamagePanel prompt={prompt} objects={objects} kind="combat" onHover={onHover} />}
        {enabledCandidate(prompt, "ASSIGN_EFFECT_DAMAGE") && <DamagePanel prompt={prompt} objects={objects} kind="effect" onHover={onHover} />}
        {type === "ORDER_TRIGGERS" && <TriggerPanel prompt={prompt} objects={objects} />}
        {/* Usually its own prompt, but an effect's optional play offers its decline as a card choice inside another one. */}
        {(type === "HAND_CHOICE" || type === "CARD_CHOICE" || enabledCandidate(prompt, "CHOOSE_CARDS")) && cardChoice && (
          <ChoicePanel prompt={prompt} choice={cardChoice} objects={objects} onHover={onHover} badges={badges} link={link} />
        )}
        {quantity ? (
          <QuantityPanel prompt={prompt} q={quantity} pending={state.pending} />
        ) : (
          enabledCandidate(prompt, "PAY_COST") && (
            <PayPanel prompt={prompt} kind={ruleKind} objects={objects} pool={snapshot.players[meId]?.runePool} onHover={onHover} badges={badges} link={link} />
          )
        )}
        <GenericPanel prompt={prompt} />
      </DecisionBox>

      <Chain snapshot={snapshot} objects={objects} meId={meId} onHover={onHover} />
      <Records state={state} snapshot={snapshot} objects={objects} />

      <footer className="rail__foot">
        <span className="muted">
          <RoomCode code={state.roomId} />
          {snapshot.series && snapshot.series.bestOf > 1 && ` · 第 ${snapshot.series.gameNumber} 局 ${snapshot.series.wins[meId] ?? 0}:${Object.entries(snapshot.series.wins).find(([id]) => id !== meId)?.[1] ?? 0}`}
          {watchers > 0 && ` · ${watchers} 人观战`}
        </span>
        <button className="btn btn--ghost btn--small" onClick={() => setPanel(panel === "report" ? null : "report")} aria-expanded={panel === "report"}>
          反馈
        </button>
        <button className="btn btn--ghost btn--small" onClick={() => setPanel(settingsOpen ? null : "settings")} aria-expanded={settingsOpen}>
          设置
        </button>
        {canRewind && (
          <button className="btn btn--ghost btn--small" onClick={() => setPanel(panel === "rewind" ? null : "rewind")} aria-expanded={panel === "rewind"}>
            回退
          </button>
        )}
        {settingsOpen && <SettingsPanel onClose={() => setPanel(null)} onGuide={() => setPanel("settings-guide")} />}
        {panel === "report" && <ReportPanel onClose={() => setPanel(null)} />}
        {panel === "rewind" && canRewind && <RewindPicker snapshot={snapshot} meId={meId} onClose={() => setPanel(null)} />}
        {(panel === "guide" || panel === "settings-guide") && (
          <TableGuide onClose={() => setPanel(panel === "settings-guide" ? "settings" : null)} />
        )}
        {panel === "help" && <Cheatsheet onClose={() => setPanel(null)} />}
        {panel === "search" && (
          <CardSearch
            onPin={(no) => {
              setPinned(no);
              setFolded(false);
              setPanel(null);
            }}
            onClose={() => setPanel(null)}
          />
        )}
        {snapshot.timing.roomStatus === "IN_PROGRESS" &&
          (confirmSurrender ? (
            <span className="rail__confirm">
              确定认输？
              <button className="btn btn--danger btn--small" onClick={() => void client.submit({ cmdType: "SURRENDER" })}>
                认输
              </button>
              <button className="btn btn--ghost btn--small" onClick={cancelSurrender}>
                继续对战
              </button>
            </span>
          ) : (
            <button ref={surrender} className="btn btn--ghost btn--small" onClick={() => setConfirmSurrender(true)}>
              认输
            </button>
          ))}
      </footer>
    </aside>
  );
}


/**
 * Whatever the player has to decide now (cards to choose, a payment, damage, trigger order, a battle, a
 * rewind request) floats over the middle of the board instead of the corner of the rail, so it is not missed.
 * It hides itself while none of its panels has anything to show. "收起" folds it into a small bar to look at
 * the board underneath; a new prompt opens it again (the box is keyed by prompt).
 * Rendered into <body>: a fixed box inside the rail would be clipped by the rail's own scrolling.
 */
function DecisionBox({ title, source, message, side, children }: { title: string; source?: GameObject; message?: string; side?: boolean; children: ReactNode }) {
  const [folded, setFolded] = useState(false);
  return createPortal(
    <div className={`decide${folded ? " is-folded" : ""}${side ? " is-side" : ""}`} role="dialog" aria-label={title} onClick={(e) => e.stopPropagation()}>
      <header className="decide__head">
        <h2 className="decide__title">
          {title}
          {/* The card whose effect asks: its name previews it, and points at it on the table. */}
          {source?.cardNo && (
            <span className="decide__source cardref" data-card-no={source.cardNo} data-object-id={source.objectId} data-link-id={source.objectId}>
              {cardName(source.cardNo)}
            </span>
          )}
        </h2>
        {!side && (
          <button className="btn btn--ghost btn--small" onClick={() => setFolded(!folded)}>
            {folded ? "展开" : "收起"}
          </button>
        )}
      </header>
      {!folded && message && <p className="decide__msg">{message}</p>}
      <div className="decide__body">{children}</div>
    </div>,
    document.body,
  );
}

function BattlePanel({ prompt, objects }: { prompt: Prompt | null; objects: Record<string, GameObject> }) {
  const cand = enabledCandidate(prompt, "DECLARE_BATTLE");
  const req = cand?.metadata?.sourceRequirements?.[0];
  const [targets, setTargets] = useState<string[]>([]);
  const [costs, setCosts] = useState<string[]>([]);
  useEffect(() => {
    setTargets([]);
    setCosts([]);
  }, [prompt?.promptId]);
  if (!cand || !req) return null;
  // Every unit at a contested battlefield fights (the server rejects partial declarations),
  // so participants are listed, not chosen.
  const attackers = fillByIndex(req.attackerChoicesByIndex, req.maxAttackerCount ?? req.minAttackerCount);
  const defenders = fillByIndex(req.targetChoicesByIndex, req.maxDefenderCount ?? req.minDefenderCount);
  const battlefieldId: string | undefined = req.battlefieldChoices?.[0]?.id;
  const required: string[] = req.requiredOptionalCosts ?? [];
  const minTargets = Number(req.minBattlefieldTargetCount ?? 0);
  const maxTargets = Number(req.maxBattlefieldTargetCount ?? 0);
  const targetChoices: Choice[] = [];
  for (const list of Object.values((req.battlefieldTargetChoicesByIndex ?? {}) as Record<string, Choice[]>))
    for (const c of list) if (!targetChoices.some((x) => x.id === c.id)) targetChoices.push(c);
  const extraCosts: Choice[] = [];
  for (const c of [...(req.optionalCostChoices ?? []), ...(req.paymentResourceChoices ?? [])] as Choice[])
    if (!required.includes(c.id) && !extraCosts.some((x) => x.id === c.id)) extraCosts.push(c);
  const toggle = (list: string[], id: string, max = Infinity) =>
    list.includes(id) ? list.filter((x) => x !== id) : max === 1 ? [id] : list.length < max ? [...list, id] : list;

  return (
    <div className="panel panel--battle">
      <p className="panel__title"><Named id={battlefieldId ?? ""} objects={objects} fallback={"战场"} /></p>
      <div className="versus">
        <div>
          <p className="muted">进攻</p>
          <ul>{attackers.map((id) => <li key={id}><Named id={id} objects={objects} />（{objects[id]?.effectivePower ?? "?"}）</li>)}</ul>
        </div>
        <div>
          <p className="muted">防守</p>
          <ul>{defenders.map((id) => <li key={id}><Named id={id} objects={objects} />（{objects[id]?.effectivePower ?? "?"}）</li>)}</ul>
        </div>
      </div>
      {maxTargets > 0 && targetChoices.length > 0 && (
        <div className="panel__group">
          <p className="small">
            进攻触发目标{req.battlefieldTargetScope ? `（${req.battlefieldTargetScope}）` : ""}
            {minTargets === 0 ? "，可不选" : `，需选 ${minTargets} 个`}
          </p>
          <div className="choices">
            {targetChoices.map((c) => (
              <button
                key={c.id}
                className={`chip${targets.includes(c.id) ? " chip--on" : ""}`}
                onClick={() => setTargets((cur) => toggle(cur, c.id, maxTargets))}
              >
                <Named id={c.id} objects={objects} fallback={c.label} />
              </button>
            ))}
          </div>
        </div>
      )}
      {extraCosts.length > 0 && (
        <div className="panel__group">
          <p className="small">可选费用</p>
          <div className="choices">
            {extraCosts.map((c) => (
              <label key={c.id} className="chip chip--toggle">
                <input type="checkbox" checked={costs.includes(c.id)} onChange={() => setCosts((cur) => toggle(cur, c.id))} />
                {paymentChoiceLabel(c.id, c.label, objects)}
              </label>
            ))}
          </div>
        </div>
      )}
      <button
        className="btn btn--primary btn--wide"
        disabled={targets.length < minTargets}
        onClick={() =>
          void client.submit({
            cmdType: "DECLARE_BATTLE",
            battlefieldId,
            attackerObjectIds: attackers,
            defenderObjectIds: defenders,
            optionalCosts: [...required, ...costs],
            ...(targets.length ? { battlefieldTargetObjectIds: targets } : {}),
          })
        }
      >
        开战
      </button>
    </div>
  );
}

function DamagePanel({ prompt, objects, kind, onHover }: { prompt: Prompt | null; objects: Record<string, GameObject>; kind: "combat" | "effect"; onHover: HoverHandler }) {
  const action = kind === "combat" ? "ASSIGN_COMBAT_DAMAGE" : "ASSIGN_EFFECT_DAMAGE";
  const cand = enabledCandidate(prompt, action);
  const md = cand?.metadata;
  const suggestion = () => (md ? (kind === "combat" ? suggestCombat(md) : suggestEffect(md)) : []);
  const [plan, setPlan] = useState<Assignment[]>([]);
  // The source a click on a target takes damage from first; any other source with points left follows.
  const [active, setActive] = useState<string | null>(null);
  useEffect(() => {
    setPlan(suggestion());
    setActive(null);
  }, [prompt?.promptId]); // eslint-disable-line react-hooks/exhaustive-deps
  const required: Required[] = md?.requiredAssignments ?? [];
  const targets = useMemo(() => [...new Set(required.flatMap((r) => r.legalTargetObjectIds))], [md]); // eslint-disable-line react-hooks/exhaustive-deps
  const placed = useCardRects(md && md.assignmentState !== "WAIT" ? targets : []);
  if (!cand || !md || md.assignmentState === "WAIT") return null;
  // Already net of marked damage and prevention, in original (pre-doubling) points.
  const lethal: Record<string, number> = md.lethalDamageThreshold ?? {};
  const targetCount = Number(md.minimumAssignedTargets ?? 0);
  // Combat order per target (CN 467.2.c): 0 bulwark first, 1 ordinary, 2 back row last; a unit with both may be either.
  const priorityOptions: Record<string, number[]> = md.targetPriorityOptions ?? {};
  const priorityOf: Record<string, number> = md.targetPriority ?? {};
  const orderMark = (t: string) => {
    if (kind !== "combat") return null;
    const opts = priorityOptions[t] ?? (t in priorityOf ? [priorityOf[t]] : []);
    if (opts.includes(0) && opts.includes(2)) return "先/后";
    if (opts.length === 1 && opts[0] === 0) return "先";
    if (opts.length === 1 && opts[0] === 2) return "后";
    return null;
  };

  const amount = (s: string, t: string) => plan.find((a) => a.sourceObjectId === s && a.targetObjectId === t)?.damage ?? 0;
  const used = (s: string) => plan.filter((a) => a.sourceObjectId === s).reduce((n, a) => n + a.damage, 0);
  const onTarget = (t: string) => plan.filter((a) => a.targetObjectId === t).reduce((n, a) => n + a.damage, 0);
  const change = (s: string, t: string, delta: number) =>
    setPlan((cur) => {
      const next = (cur.find((a) => a.sourceObjectId === s && a.targetObjectId === t)?.damage ?? 0) + delta;
      const rest = cur.filter((a) => !(a.sourceObjectId === s && a.targetObjectId === t));
      return next > 0 ? [...rest, { sourceObjectId: s, targetObjectId: t, damage: next }] : rest;
    });
  const canTake = (r: Required, t: string) => r.legalTargetObjectIds.includes(t) && used(r.sourceObjectId) < r.damage;
  const add = (t: string) => {
    const preferred = required.find((r) => r.sourceObjectId === active);
    const r = preferred && canTake(preferred, t) ? preferred : required.find((x) => canTake(x, t));
    if (r) change(r.sourceObjectId, t, 1);
  };
  const remove = (t: string) => {
    const s = active && amount(active, t) > 0 ? active : [...required].reverse().find((r) => amount(r.sourceObjectId, t) > 0)?.sourceObjectId;
    if (s) change(s, t, -1);
  };
  const totalsOk = required.every((r) => used(r.sourceObjectId) === r.damage);
  const targetsOk = kind === "combat" || plan.filter((a) => a.damage > 0).length === targetCount;
  const unplaced = targets.filter((t) => !placed[t]);
  // Combat damage goes in order: a target must take lethal before the next one gets any. The plan breaking that is
  // named here (the server would refuse it); the server's long guidance stays on the hint's tooltip.
  const blocker =
    kind === "combat"
      ? orderBlocker(targets, onTarget, lethal, (t) => priorityOptions[t] ?? (t in priorityOf ? [priorityOf[t]] : [1]), new Set(md.damageImmuneTargetIds ?? []))
      : null;

  return (
    <div className="panel panel--damage">
      <div className="dmg-sources">
        {required.map((r) => (
          <button
            key={r.sourceObjectId}
            className={`dmg-source${active === r.sourceObjectId ? " is-active" : ""}${used(r.sourceObjectId) === r.damage ? " is-done" : ""}`}
            onClick={() => setActive(active === r.sourceObjectId ? null : r.sourceObjectId)}
            disabled={required.length < 2}
          >
            <Named id={r.sourceObjectId} objects={objects} />
            <b key={used(r.sourceObjectId)}>
              {used(r.sourceObjectId)}/{r.damage}
            </b>
          </button>
        ))}
      </div>
      {kind === "effect" && targetCount > 0 && <p className={`small${targetsOk ? " muted" : " warn"}`}>正好分给 {targetCount} 个目标，每个至少 1 点</p>}
      {blocker && (
        <p className="small warn" title={md.assignmentGuidance ?? undefined}>
          先把 <Named id={blocker} objects={objects} /> 分到致命，再分给下一个
        </p>
      )}
      {/* A target not on the table (rare) keeps a row here. */}
      {unplaced.map((t) => (
        <div key={t} className="dmg__row">
          <span>
            <Named id={t} objects={objects} />
            <span className="muted small">（致命 {lethal[t] ?? 0}）</span>
          </span>
          <span className="stepper">
            <button onClick={() => remove(t)} aria-label="减少">−</button>
            <b>{onTarget(t)}</b>
            <button onClick={() => add(t)} aria-label="增加">+</button>
          </span>
        </div>
      ))}
      <div className="dmg-actions">
        {/* 清空 to hand out every point by hand; 重置 back to the suggested split. */}
        <span className="dmg-actions__undo">
          <button className="btn btn--ghost btn--small" onClick={() => setPlan([])} disabled={plan.length === 0}>
            清空
          </button>
          <button className="btn btn--ghost btn--small" onClick={() => setPlan(suggestion())}>
            重置
          </button>
        </span>
        <button
          className="btn btn--primary"
          disabled={!totalsOk || !targetsOk}
          onClick={() =>
            void client.submit(
              kind === "combat"
                ? { cmdType: action, battleId: md.battleId, battlefieldId: md.battlefieldId, assignments: plan.filter((a) => a.damage > 0) }
                : { cmdType: action, stackItemId: md.stackItemId, assignments: plan.filter((a) => a.damage > 0) },
            )
          }
        >
          确认伤害分配
        </button>
      </div>
      {createPortal(
        <div className="dmgmarks">
          {targets.map((t) => {
            const r = placed[t];
            if (!r) return null;
            const n = onTarget(t);
            const l = lethal[t] ?? 0;
            const full = !required.some((x) => canTake(x, t));
            return (
              <div
                key={t}
                className={`dmgmark${n > 0 && n >= l ? " is-lethal" : ""}${n > 0 ? " is-hit" : ""}${blocker === t ? " is-next" : ""}`}
                style={{ left: r.left, top: r.top, width: r.width, height: r.height }}
              >
                {/* The card itself: a click adds a point, a right click takes one back. */}
                {/* Lies over the card, so it passes the card's hover preview on; not `disabled`, which would stop
                    the mouse events that preview needs. */}
                <button
                  className="dmgmark__hit"
                  onClick={() => !full && add(t)}
                  onContextMenu={(e) => {
                    e.preventDefault();
                    // A long press on touch reads the card instead; − takes a point back there.
                    if (n > 0 && !touchPointer()) remove(t);
                  }}
                  onPointerDown={holdToRead(objects[t]?.cardNo, objects[t]).onPointerDown}
                  onMouseEnter={(e) => onHover(objects[t]?.cardNo ?? null, objects[t], e.currentTarget.getBoundingClientRect())}
                  onMouseLeave={() => onHover(null)}
                  aria-disabled={full}
                  aria-label={`给 ${cardName(objects[t]?.cardNo)} 加 1 点`}
                />
                {/* Flashes each time the count changes. */}
                {n > 0 && <span key={n} className="dmgmark__flash" aria-hidden />}
                {orderMark(t) && <span className="dmgmark__order">{orderMark(t)}</span>}
                <span className="dmgmark__ctl">
                  <button onClick={() => remove(t)} disabled={n === 0} aria-label="减少">
                    −
                  </button>
                  <b key={n}>{n}</b>
                  <i>/{l}</i>
                  <button onClick={() => add(t)} disabled={full} aria-label="增加">
                    +
                  </button>
                </span>
              </div>
            );
          })}
        </div>,
        document.body,
      )}
    </div>
  );
}

/**
 * The target a combat damage plan must bring to lethal before its other hits are legal, or null when the plan keeps
 * the order (CN 467.2.c, and the server's guidance): bulwark (0) before ordinary (1) before back row (2), a unit with
 * both counting as either, same rank in any order; and one target lethal before the next gets any. Immune targets are
 * left out. The server stays the judge: this only names the first problem it sees.
 */
function orderBlocker(
  targets: string[],
  onTarget: (t: string) => number,
  lethal: Record<string, number>,
  ranks: (t: string) => number[],
  immune: Set<string>,
): string | null {
  const live = targets.filter((t) => !immune.has(t));
  const full = (t: string) => onTarget(t) >= (lethal[t] ?? 0);
  const hit = live.filter((t) => onTarget(t) > 0);
  // A target not yet lethal blocks any hit on a target that must come after it.
  for (const u of live) {
    if (full(u)) continue;
    const latest = Math.max(...ranks(u));
    if (hit.some((t) => t !== u && Math.min(...ranks(t)) > latest)) return u;
  }
  // Two targets hit but neither lethal: the first one had to be finished before the second got any.
  const partial = hit.filter((t) => !full(t));
  if (partial.length > 1) return [...partial].sort((a, b) => onTarget(b) - onTarget(a))[0];
  return null;
}

/**
 * Where the given objects' cards are on screen, followed every frame while the hook is in use (cards move when
 * the table re-lays out); an object not on the table has no entry. Updates only when something moved.
 */
function useCardRects(ids: string[]) {
  const [rects, setRects] = useState<Record<string, { left: number; top: number; width: number; height: number }>>({});
  const key = ids.join(",");
  useEffect(() => {
    if (!ids.length) {
      setRects({});
      return;
    }
    let frame = 0;
    let last = "";
    const tick = () => {
      const next: Record<string, { left: number; top: number; width: number; height: number }> = {};
      for (const id of ids) {
        const r = document.querySelector(`.board [data-oid="${CSS.escape(id)}"] > .card-slot`)?.getBoundingClientRect();
        if (r && r.width) next[id] = { left: Math.round(r.left), top: Math.round(r.top), width: Math.round(r.width), height: Math.round(r.height) };
      }
      const now = JSON.stringify(next);
      if (now !== last) {
        last = now;
        setRects(next);
      }
      frame = requestAnimationFrame(tick);
    };
    tick();
    return () => cancelAnimationFrame(frame);
  }, [key]); // eslint-disable-line react-hooks/exhaustive-deps
  return rects;
}

function TriggerPanel({ prompt, objects }: { prompt: Prompt | null; objects: Record<string, GameObject> }) {
  const cand = enabledCandidate(prompt, "ORDER_TRIGGERS");
  const md = cand?.metadata;
  // The order belongs to one prompt: a fresh prompt starts from the server's order, never an empty or stale list.
  const [saved, setSaved] = useState<{ promptId?: string; ids: string[] }>({ ids: [] });
  if (!cand || !md) return null;
  const order: string[] = saved.promptId === prompt?.promptId ? saved.ids : (md.orderedTriggerIds ?? md.triggerIds ?? []);
  const setOrder = (f: (cur: string[]) => string[]) => setSaved({ promptId: prompt?.promptId, ids: f(order) });
  const triggers: Record<string, { sourceObjectId?: string; effectKind?: string; summary?: string }> = Object.fromEntries(
    (md.triggers ?? []).map((t: any) => [t.triggerId, t]),
  );
  const move = (i: number, d: number) =>
    setOrder((cur) => {
      const next = [...cur];
      const j = i + d;
      if (j < 0 || j >= next.length) return cur;
      [next[i], next[j]] = [next[j], next[i]];
      return next;
    });
  return (
    <div className="panel">
      <p className="muted small">从上到下依次结算。</p>
      <ol className="order">
        {order.map((id, i) => (
          <motion.li key={id} layout transition={{ duration: 0.16 }}>
            <span className="order__name">
              <Named id={triggers[id]?.sourceObjectId ?? ""} objects={objects} fallback={triggers[id]?.effectKind ?? id} />
              {triggers[id]?.summary && <small>{triggers[id].summary}</small>}
            </span>
            <span className="order__moves">
              <button onClick={() => move(i, -1)} disabled={i === 0} aria-label="上移">↑</button>
              <button onClick={() => move(i, 1)} disabled={i === order.length - 1} aria-label="下移">↓</button>
            </span>
          </motion.li>
        ))}
      </ol>
      <button className="btn btn--primary btn--wide" onClick={() => void client.submit({ cmdType: "ORDER_TRIGGERS", orderedTriggerIds: order })}>
        确认顺序
      </button>
    </div>
  );
}

type ChoicePanelProps = {
  prompt: Prompt | null;
  choice: CardChoice;
  objects: Record<string, GameObject>;
  onHover: RailProps["onHover"];
  badges?: Map<string, number>;
  link?: PointedLink;
};

/**
 * The cards on offer, picked here or on the board (the same selection). A card that is on the table carries its
 * object id (data-link-id): under the pointer it marks its twin on the board, and the other way round.
 */
function ChoicePanel({ prompt, choice, objects, onHover, badges, link }: ChoicePanelProps) {
  const { cand, choices, min, max, picked, toggle, submit: submitIds } = choice;
  const md = cand.metadata ?? {};
  const submit = () => submitIds(picked);
  const linked = (id: string) => link?.from === "board" && link.id === id;
  // An optional ability asks "pick its source/target to use it; pick nothing to give it up" (艾克's 绝念 recycles
  // itself as the cost). With one card on offer a plain "continue" button silently declined it, so offer the two
  // answers as buttons instead.
  const confirmation = min === 0 && /CONFIRMATION|OPTIONAL/.test(String(md.choiceWindow ?? ""));
  if (choice.confirmOne)
    return (
      <div className="panel">
        {md.reason && typeof md.reason === "string" && !/^[A-Z_]+$/.test(md.reason) && <p className="small">{md.reason}</p>}
        <div className="choices choices--cards">
          <span className="choices__slot">
            <Card object={objects[choices[0].id]} cardNo={objects[choices[0].id] ? undefined : choiceCardNo(choices[0].label, choices[0].id)} size="board" onHover={onHover} />
          </span>
        </div>
        <div className="choice-answer">
          <button className="btn btn--primary" onClick={() => submitIds([choices[0].id])}>
            {choice.skipContinues ? "选为目标" : "发动"}
          </button>
          <button className="btn btn--ghost" onClick={() => submitIds([])}>
            {choice.skipContinues ? SKIP_CONTINUES : "放弃"}
          </button>
        </div>
      </div>
    );
  // Some choices are an order (insight puts the kept cards back top first in the order picked); number the picks.
  const ordered = max > 1 && /ORDER/.test(String(md.choiceWindow ?? ""));
  const viewed: Choice[] = Array.isArray(md.viewedCards) ? md.viewedCards : [];
  const seenOnly = viewed.filter((v) => !choices.some((c) => c.id === v.id));
  const cards = [...choices, ...seenOnly].some((c) => objects[c.id] || choiceCardNo(c.label, c.id));
  // Insight recycles the cards picked: they sink and say so, the kept ones stay up.
  const insight = md.choiceWindow === "INSIGHT";

  return (
    <div className="panel">
      {md.reason && typeof md.reason === "string" && !/^[A-Z_]+$/.test(md.reason) && <p className="small">{md.reason}</p>}
      {choice.stepLabel && <p className="small">{choice.stepLabel}</p>}
      {/* Options that are not cards (an ability's effects) read as whole rows, so a long effect is not a squeezed chip. */}
      <div className={`choices${cards ? " choices--cards" : " choices--options"}${insight ? " choices--insight" : ""}`}>
        {choices.map((c) => {
          const o = objects[c.id];
          const on = picked.includes(c.id);
          const order = ordered && on ? picked.indexOf(c.id) + 1 : undefined;
          // A privately viewed card (e.g. the top of the deck) is not on the table; its label names it.
          const cardNo = o ? undefined : choiceCardNo(c.label, c.id);
          return o || cardNo ? (
            <span key={c.id} className={`choices__slot${on ? " is-picked" : ""}`} data-order={order} data-link-id={o ? c.id : undefined}>
              <Card
                object={o}
                cardNo={cardNo}
                size="board"
                marks={[on ? "selected" : "legal", linked(c.id) ? "linked" : null]}
                onClick={() => toggle(c.id)}
                onHover={onHover}
                title={c.reason ?? undefined}
                badge={badges?.get(c.id)}
                animate={false}
              />
            </span>
          ) : cards ? (
            <button key={c.id} className={`chip${on ? " chip--on" : ""}`} onClick={() => toggle(c.id)} title={c.reason ?? undefined}>
              {order ? `${order}. ` : ""}
              {c.label}
            </button>
          ) : (
            <button key={c.id} className={`option${on ? " is-on" : ""}`} onClick={() => toggle(c.id)} aria-pressed={on}>
              {order ? `${order}. ` : ""}
              {c.label}
            </button>
          );
        })}
        {/* The rest of what the effect looked at (e.g. the four non-units under 增援): seen, not choosable. */}
        {seenOnly.map((v) => {
          const cardNo = choiceCardNo(v.label, v.id);
          return cardNo ? (
            <span key={v.id} className="choices__slot choices__slot--seen">
              <Card cardNo={cardNo} size="board" onHover={onHover} title={v.reason ?? undefined} />
            </span>
          ) : (
            <span key={v.id} className="chip chip--seen" title={v.reason ?? undefined}>
              {v.label}
            </span>
          );
        })}
      </div>
      <button className="btn btn--primary btn--wide" disabled={picked.length < min} onClick={submit}>
        {choices.length === 0 && !/^(HAND|CARD)_CHOICE$/.test(prompt?.view?.type ?? "")
          ? cand.label
          : picked.length === 0 && choice.skipContinues
            ? SKIP_CONTINUES
            : choiceButtonText(String(md.choiceWindow ?? ""), picked.length, min, max, confirmation, cards ? "张" : "项")}
      </button>
    </div>
  );
}

const SKIP_CONTINUES = "不选目标，继续结算";

/**
 * The confirm button says what the pick does. Insight recycles the picked cards and leaves the rest on top of
 * the deck (CN 洞察); insight's order step puts the picked cards back top first. The city opening's insight
 * (后手洞察) looks at one card before the first draw, so either way the draw follows (P1-18).
 */
function choiceButtonText(window: string, picked: number, min: number, max: number, confirmation: boolean, unit: string) {
  if (window === "INSIGHT") return picked === 0 ? "都留在牌堆顶" : `回收 ${picked} 张`;
  if (window === "S5_OPENING_INSIGHT") return picked === 0 ? "保留并抽牌" : "回收并抽牌";
  if (window === "INSIGHT_ORDER") return picked < min ? `依次点选放回顺序（${picked}/${min}）` : "按此顺序放回";
  if (picked === 0 && min === 0) return confirmation ? "放弃" : "不选";
  // Until enough are picked the disabled button says how many more; then what confirming sends.
  if (picked < min) return `还需选择 ${min - picked} ${unit}`;
  return max > 1 ? `确认（${picked}）` : "确认";
}

/**
 * Payment windows come in two shapes. With selection steps the player picks one option
 * (pay / decline / a rule choice), optionally adding rune recycles. Without steps the player
 * pays every listed spend item and may add rune recycles to raise power.
 *
 * An option that is a rune or unit on the table (雷霆之纹 recycles one of your runes, 帝王神坛 returns one of
 * your units there) shows as that card: same-named runes would be identical buttons, and the card shows which
 * one is exhausted. The player picks a card, then confirms.
 */
/** Up to this many numbers are buttons; a wider range is typed. */
const QUANTITY_BUTTONS = 12;

/**
 * Every number in the range at once. The server asks it in halves; after the pick, the later rounds are sent
 * by themselves and the box shows the pick until the number is settled.
 */
function QuantityPanel({ prompt, q, pending }: { prompt: Prompt | null; q: QuantityChoice; pending: boolean }) {
  // Read once per question: answering the round narrows the kept pick, and the box keeps showing it meanwhile.
  const [followed, setFollowed] = useState(() => followedQuantity(q));
  const [typed, setTyped] = useState(String(q.min));
  const [clicked, setClicked] = useState<number | null>(null);
  const answer = (id: string) =>
    void client.submit({ cmdType: "PAY_COST", paymentId: q.paymentId, paymentWindow: q.paymentWindow, paymentChoiceIds: [id] }).then((r) => {
      if (r?.accepted) return;
      // Refused, or the connection broke: the same question stands, and the player picks again from what is left.
      forgetQuantity();
      setFollowed(null);
      setClicked(null);
    });
  const send = (value: number) => {
    const half = halfFor(q, value);
    if (half) answer(half.id);
  };
  // A new question forgets an old pick; a round that only narrows the pick is answered here.
  useEffect(() => {
    if (!followed) forgetQuantity();
  }, []); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => {
    if (followed && !pending && answerRound(q, prompt?.promptId)) send(followed.value);
  }, [pending]); // eslint-disable-line react-hooks/exhaustive-deps
  const pick = (value: number) => {
    if (value < q.min || value > q.max || !answerRound(q, prompt?.promptId)) return;
    aimQuantity(q, value);
    setClicked(value);
    send(value);
  };

  const from = followed?.from ?? q.min;
  const to = followed?.to ?? q.max;
  const chosen = followed?.value ?? clicked ?? undefined;
  const back = q.back && (
    <button className="btn btn--wide" disabled={chosen != null || pending} onClick={() => answerRound(q, prompt?.promptId) && answer(q.back!)}>
      返回
    </button>
  );
  if (to - from + 1 > QUANTITY_BUTTONS) {
    const n = Number(typed);
    return (
      <div className="panel">
        <div className="tempo">
          <input
            className="input"
            type="number"
            min={q.min}
            max={q.max}
            value={chosen ?? typed}
            disabled={chosen != null}
            onChange={(e) => setTyped(e.target.value)}
            aria-label={`${q.min}–${q.max}`}
          />
          <button
            className="btn btn--primary"
            disabled={chosen != null || pending || !Number.isInteger(n) || n < q.min || n > q.max}
            onClick={() => pick(n)}
          >
            确认
          </button>
        </div>
        {back}
      </div>
    );
  }
  return (
    <div className="panel">
      <div className="choices choices--numbers">
        {Array.from({ length: to - from + 1 }, (_, i) => from + i).map((n) => (
          <button
            key={n}
            className={`btn${n === chosen ? " btn--primary" : ""}`}
            disabled={chosen != null || pending}
            onClick={() => pick(n)}
          >
            {n}
          </button>
        ))}
      </div>
      {back}
    </div>
  );
}

function PayPanel({
  prompt,
  kind,
  objects,
  pool,
  onHover,
  badges,
  link,
}: {
  prompt: Prompt | null;
  /** Which question a rule choice is. */
  kind?: string | null;
  objects: Record<string, GameObject>;
  pool?: { mana: number; power: number };
} & Pick<RailProps, "onHover" | "badges" | "link">) {
  const cand = enabledCandidate(prompt, "PAY_COST");
  const [recycles, setRecycles] = useState<string[]>([]);
  const [picked, setPicked] = useState<string | null>(null);
  useEffect(() => {
    setRecycles([]);
    setPicked(null);
  }, [prompt?.promptId]);
  if (!cand) return null;
  const md = cand.metadata ?? {};
  if (md.serverPaymentState === "WAIT") return null;
  // A choice midway through an effect, offered as one flat list: laid out by what each option does.
  const ruleChoice = md.paymentWindow === "RULE_REPLACEMENT";
  const steps = (cand.selectionSteps ?? []).map((s) => (ruleChoice ? { ...s, choices: plainDecline(s.choices, kind, objects) } : s));
  if (ruleChoice && steps.length === 1) {
    const parts = ruleChoiceParts(steps[0].choices, objects, kind);
    if (needsLayout(parts))
      return (
        <RuleChoiceBody
          key={prompt?.promptId}
          parts={parts}
          paymentId={md.paymentId}
          paymentWindow={md.paymentWindow}
          objects={objects}
          onHover={onHover}
          badges={badges}
          link={link}
        />
      );
  }
  const tableObject = (c: Choice) =>
    choiceObjectIds(c)
      .map((id) => objects[id])
      .find((o) => o?.cardNo && o.tags.some((t) => t === "CARD_TYPE:RUNE" || t === "CARD_TYPE:UNIT"));
  // Cards only when every option does the same thing to its own rune or unit. Two options on one card (keep or
  // banish it) or different verbs (remove one target, restore another) stay buttons that say what they do.
  const options = (steps[0]?.choices ?? []).filter((c: Choice) => !wayOut(c.id));
  const optionObjects = options.map((c) => tableObject(c)?.objectId);
  const verbs = new Set(options.map((c) => (c.id.includes(":") ? c.id.split(":")[0] : "")));
  const cardOptions =
    options.length > 0 && verbs.size === 1 && optionObjects.every(Boolean) && new Set(optionObjects).size === options.length
      ? options
      : [];
  const chosen = cardOptions.length === 1 ? cardOptions[0].id : picked;
  const spend: Choice[] = md.paymentChoices ?? [];
  const resources: Choice[] = steps.length ? steps.slice(1).flatMap((s) => s.choices as Choice[]) : md.paymentResourceChoices ?? [];
  const recycleOptions = resources.filter((c, i) => isRecycle(c.id) && resources.findIndex((x) => x.id === c.id) === i);
  // Each option of a rule choice can be paid as it stands and says what it costs, and the server takes exactly one:
  // nothing is worked out from the pool, and no rune is tapped or recycled on top of it.
  const cost = ruleChoice ? undefined : (md.cost as { mana?: number; power?: number; powerByTrait?: Record<string, number> } | undefined);
  const decline = (id: string) => client.submit({ cmdType: "PAY_COST", paymentId: md.paymentId, paymentWindow: md.paymentWindow, paymentChoiceIds: [id] });
  // The pay command itself taps runes for mana the pool lacks.
  const tapChoices = [...resources, ...((md.paymentResourceChoices ?? []) as Choice[])].map((c) => c.id).filter((id, i, all) => isTap(id) && all.indexOf(id) === i);
  const missingMana = Math.max(0, (cost?.mana ?? 0) - (pool?.mana ?? 0));
  const canTap = tapChoices.length >= missingMana;
  // Power the pool lacks is covered by recycling runes in the same payment; pick the unpicked ones.
  const missingPower = Math.max(0, (cost?.power ?? 0) - (pool?.power ?? 0) - recycles.length);
  const extraRecycles = recycleOptions.map((c) => c.id).filter((id) => !recycles.includes(id)).slice(0, missingPower);
  const canPay = canTap && extraRecycles.length >= missingPower;
  const pay = (ids: string[]) =>
    client.submit({ cmdType: "PAY_COST", paymentId: md.paymentId, paymentWindow: md.paymentWindow, paymentChoiceIds: [...tapChoices.slice(0, missingMana), ...ids, ...recycles, ...extraRecycles] });
  const payLabel = (base: string) => {
    const pre = [missingMana > 0 && `横置 ${missingMana} 枚符文`, missingPower > 0 && `回收 ${missingPower} 枚符文`].filter(Boolean).join("、");
    return pre ? `${pre}并${base}` : base;
  };
  const toggle = (id: string) => setRecycles((cur) => (cur.includes(id) ? cur.filter((x) => x !== id) : [...cur, id]));

  return (
    <div className="panel">
      {cost && (cost.mana || cost.power) ? (
        <p className="small">
          需要支付
          {cost.mana ? <span className="sym sym--mana">{cost.mana}</span> : null}
          {cost.power ? ` ${cost.power} 符能` : ""}
          {pool && <span className="muted">（法力池：{pool.mana} 法力，{pool.power} 符能）</span>}
        </p>
      ) : null}
      {!canPay && <p className="small warn">{canTap ? "符能不足，可回收的符文也不够" : "法力不足，可用的未横置符文也不够"}，只能选择放弃。</p>}
      {recycleOptions.length > 0 && (
        <div className="panel__group">
          <p className="small">可回收符文来支付符能：</p>
          <div className="choices">
            {recycleOptions.map((c) => (
              <label key={c.id} className="chip chip--toggle">
                <input type="checkbox" checked={recycles.includes(c.id)} onChange={() => toggle(c.id)} />
                {paymentChoiceLabel(c.id, c.label, objects)}
              </label>
            ))}
          </div>
        </div>
      )}
      {cardOptions.length > 0 && (
        <div className="choices choices--cards">
          {cardOptions.map((c: Choice) => {
            const o = tableObject(c)!;
            return (
              <span key={c.id} className="choices__slot">
                <Card
                  object={o}
                  size="board"
                  marks={chosen === c.id ? ["selected"] : ["legal"]}
                  onClick={() => setPicked(c.id)}
                  onHover={onHover}
                  title={c.label}
                />
              </span>
            );
          })}
        </div>
      )}
      {steps.length ? (
        <div className="tempo">
          {cardOptions.length > 0 && (
            <button className="btn btn--wide btn--primary" disabled={!chosen || !canPay} onClick={() => chosen && void pay([chosen])}>
              {payLabel("确认")}
            </button>
          )}
          {steps[0].choices.filter((c) => !cardOptions.includes(c)).map((c) => (
            <button
              key={c.id}
              className={`btn btn--wide${wayOut(c.id) ? "" : " btn--primary"}`}
              disabled={!wayOut(c.id) && !canPay}
              onClick={() => void (wayOut(c.id) ? decline(c.id) : pay([c.id]))}
            >
              {wayOut(c.id) ? c.label : payLabel(choiceText(c, objects))}
            </button>
          ))}
        </div>
      ) : (
        <button className="btn btn--primary btn--wide" disabled={!canPay} onClick={() => void pay(spend.map((c) => c.id))}>
          {payLabel(spend.length ? spend.map((c) => c.label).join("，") : "确认支付")}
        </button>
      )}
    </div>
  );
}

const HANDLED = new Set([
  "PLAY_CARD", "MOVE_UNIT", "TAP_RUNE", "RECYCLE_RUNE", "ACTIVATE_ABILITY", "LEGEND_ACT", "HIDE_CARD", "REVEAL_CARD",
  "ASSEMBLE_EQUIPMENT", "DECLARE_BATTLE", "ASSIGN_COMBAT_DAMAGE", "ORDER_TRIGGERS", "CHOOSE_HAND_CARDS", "CHOOSE_CARDS", "REFUSE_PLAY_PAYMENT",
  "PAY_COST", "MULLIGAN", "SURRENDER", "WAIT", "SUBMIT_DECK", "READY", "UNREADY", ...TEMPO_ACTIONS,
]);

/** Fallback for any enabled server action the table has no dedicated control for yet. */
function GenericPanel({ prompt }: { prompt: Prompt | null }) {
  const extra = (prompt?.candidates ?? []).filter((c) => c.enabled && !HANDLED.has(c.action) && c.commandTemplate);
  if (!extra.length) return null;
  return (
    <div className="panel">
      {extra.map((c) => (
        <button
          key={c.action}
          className="btn btn--wide"
          onClick={() => {
            const cmd: Record<string, unknown> = { cmdType: c.commandTemplate!.cmdType };
            for (const b of c.commandTemplate!.bindings) {
              if (b.source === "candidateMetadata") {
                const k = b.metadataKey ?? b.metadataKeys?.[0];
                if (k && c.metadata?.[k] != null) cmd[b.field] = c.metadata[k];
              }
            }
            void client.submit(cmd);
          }}
        >
          {c.label}
        </button>
      ))}
    </div>
  );
}

/**
 * The chain, in one place: what resolves next leads, with its art and text; whatever waits under it follows as
 * compact rows. The side's colour runs down each row's edge. Arrows to targets are drawn for the leading entry
 * and for a row under the pointer (ChainArrows).
 */
function Chain({ snapshot, objects, meId, onHover }: { snapshot: Snapshot; objects: Record<string, GameObject>; meId: string; onHover: RailProps["onHover"] }) {
  if (!snapshot.stack?.length) return null;
  const items = [...snapshot.stack].reverse();
  return (
    <section className="chain" aria-label="结算链">
      <h3 className="rail__sub">结算链</h3>
      <ol>
        {items.map((item, i) => {
          // Masked by the server (a face-down source): card number and effect code read "HIDDEN". A source that
          // merely can no longer be followed (sourceVisibility alone) leaves a public effect, shown as usual.
          const hidden = item.cardNo === "HIDDEN" || item.effectKind === "HIDDEN";
          const src = (item.sourceObjectId as string) ?? "";
          const no = hidden ? undefined : (item.cardNo as string) ?? objects[src]?.cardNo ?? undefined;
          const info = cardInfo(no);
          // An ability names itself; a spell's own text is what it will do.
          const ability = typeof item.abilityLabel === "string" && item.abilityLabel ? item.abilityLabel : undefined;
          const name = hidden ? "未公开的效果" : info?.name ?? ability ?? String(item.effectKind ?? "效果");
          // The server's label often repeats the card's name ("学徒铁匠：移动后…"); the row already shows it.
          const abilityText = ability && info?.name && ability.startsWith(`${info.name}：`) ? ability.slice(info.name.length + 1) : ability;
          const next = i === 0;
          return (
            <li
              key={(item.stackItemId as string) ?? i}
              data-stack={item.stackItemId as string}
              className={`chain__item chain__item--${item.controllerId === meId ? "me" : "opp"}${next ? " is-next" : ""}`}
              onMouseEnter={(e) => onHover(no ?? null, undefined, e.currentTarget.getBoundingClientRect())}
              onMouseLeave={() => onHover(null)}
              {...holdToRead(no)}
            >
              {info?.image ? <img className="chain__art" src={info.image} alt="" /> : <span className="chain__art card__back" />}
              <div className="chain__body">
                <p className="chain__name">{name}</p>
                {!hidden && abilityText && info && <p className="chain__ability">{abilityText}</p>}
                {next && !hidden && !ability && info?.effect && (
                  <p className="chain__text">
                    <EffectText text={info.effect} />
                  </p>
                )}
              </div>
            </li>
          );
        })}
      </ol>
    </section>
  );
}

/** Server descriptions sometimes embed raw object ids; show card names instead. */
function readable(text: string, objects: Record<string, GameObject>, pattern: RegExp | null) {
  const named = pattern ? text.replace(/STACK-\d+-/g, "").replace(pattern, (id) => `「${cardName(objects[id]?.cardNo)}」`) : text;
  return orderedItem(named) ?? named;
}

// Resolution lines for queued items carry the item's internal key, e.g.
// "ordered-movement-87-1-「后巷酒吧」-BATTLEFIELD_UNIT_MOVED_AWAY_POWER_MODIFIER-「冰谷弓箭手」 结算".
// Keep the card that owns the item (named right before its ability key, else the first card named)
// and say what kind of item it was.
const ORDERED_KINDS: [RegExp, string][] = [
  [/LAST_BREATH|^TRIGGER-death-/, "绝念"],
  [/^TRIGGER-/, "触发技能"],
  [/^movement-/, "移动触发"],
  [/^conquest-/, "征服效果"],
  [/^held-/, "据守效果"],
  [/^delayed-/, "延迟效果"],
  [/^ephemeral-/, "瞬息效果"],
  [/^copy-/, "复制效果"],
  [/^(printed-)?predict-/, "预知"],
];

function orderedItem(text: string) {
  const m = /^ordered-(\S+)\s+(\S+)$/.exec(text);
  if (!m) return null;
  const [, key, verb] = m;
  const kind = ORDERED_KINDS.find(([re]) => re.test(key))?.[1] ?? "效果";
  const source = /(「[^」]+」)-[A-Z][A-Z0-9_]*(?:-|$)/.exec(key)?.[1] ?? /「[^」]+」/.exec(key)?.[0];
  return source ? `${source}的${kind}${verb}` : `${kind}${verb}`;
}

// A rune tap (or recycle) is followed by a "gained mana (power)" event saying the same thing.
const ECHOES: Record<string, string> = { MANA_GAINED: "RUNE_TAPPED", POWER_GAINED: "RUNE_RECYCLED" };

/** Drops echo lines and folds identical consecutive lines into one with a count. */
function compact(entries: ClientState["log"]) {
  const out: { entry: ClientState["log"][number]; count: number }[] = [];
  let prevKind = "";
  for (const e of entries) {
    const echo = ECHOES[e.kind] === prevKind;
    prevKind = e.kind;
    if (echo) continue;
    const last = out[out.length - 1];
    // Two reveals (or payments) read alike but show different cards (runes), so they are never folded into one line.
    const own = e.cards || e.pay;
    if (last && last.entry.text === e.text && last.entry.tone === e.tone && last.entry.actor === e.actor && !own && !last.entry.cards && !last.entry.pay)
      last.count++;
    else out.push({ entry: e, count: 1 });
  }
  return out;
}

// Bookkeeping the table already shows (mana in the pool, passes, phase steps); hidden unless the
// player asks for the full record. A payment with runes or a cost to itemise stays in view (see `shown`).
const ROUTINE = new Set([
  "MANA_GAINED", "RUNE_TAPPED", "POWER_GAINED", "RUNE_POOL_CLEARED", "PRIORITY_PASSED", "FOCUS_PASSED",
  "TURN_START_BEGAN", "MAIN_PHASE_BEGAN", "OBJECTS_READIED", "TURN_END_CLEANUP_STARTED", "TURN_END_DECLARED",
  "PERMANENT_CONFIRMED", "TRIGGER_QUEUED", "TRIGGERS_MOVED_TO_STACK", "UNTIL_END_OF_TURN_EXPIRED",
  "CLEANUP_REPEATED", "STACK_ITEM_SUSPENDED", "COST_PAID", "RUNE_RECYCLED",
]);
const LOG_KEY = "riftbound.web.fullLog";

// Steps of a larger action that the action's own lines already tell (a battle's opening, cleanup and close, a
// played unit arriving): folded under their action until opened. Anything not listed stays in view.
const PROCEDURAL = new Set([
  "BATTLEFIELD_CONTESTED", "SPELL_DUEL_STARTED", "SPELL_DUEL_CLOSED", "BATTLE_DAMAGE_ASSIGNMENT_OPENED", "DAMAGE_REMOVED",
  "BATTLE_CLEANUP_COMPLETED", "BATTLE_RESULT_DETERMINED", "CONTROL_CONFIRMED", "BATTLE_CLOSED", "TRIGGER_CONFIRMED",
  "REFLEXIVE_COPY_CREATED", "UNIT_PLAYED_TO_BASE", "UNIT_PLAYED_TO_BATTLEFIELD", "TOKEN_CEASED_TO_EXIST", "TRIGGERS_ORDERED",
  "PAYMENT_WINDOW_OPENED", "PAYMENT_WINDOW_CLOSED", "BATTLE_ROLES_ASSIGNED", "LEGEND_EXHAUSTED",
]);

/**
 * The rail's lower half: the match record and the room chat, one tab each. Opponent lines that come in while
 * the record is showing put a count on the chat tab until it is opened.
 */
function Records({ state, snapshot, objects }: { state: ClientState; snapshot: Snapshot; objects: Record<string, GameObject> }) {
  const meId = state.handle;
  const [tab, setTab] = useState<"log" | "chat">("log");
  // The unsent chat line lives here, not in the chat tab, so a look at the record does not wipe it.
  const draft = useState("");
  // Bumped by Enter (openChat) so the chat line takes focus once it is drawn.
  const [focusChat, setFocusChat] = useState(0);
  useEffect(() => {
    const show = () => {
      setTab("chat");
      setFocusChat((n) => n + 1);
    };
    addEventListener("rb:open-chat", show);
    return () => removeEventListener("rb:open-chat", show);
  }, []);
  const [full, setFull] = useState(() => {
    try {
      return localStorage.getItem(LOG_KEY) === "on";
    } catch {
      return false;
    }
  });
  const toggle = () =>
    setFull((on) => {
      try {
        localStorage.setItem(LOG_KEY, on ? "off" : "on");
      } catch {
        /* not remembered */
      }
      return !on;
    });
  const last = state.chat[state.chat.length - 1]?.id ?? "";
  const [read, setRead] = useState(last);
  useEffect(() => {
    if (tab === "chat") setRead(last);
  }, [tab, last]);
  const unread = tab === "chat" ? 0 : state.chat.slice(state.chat.findIndex((c) => c.id === read) + 1).filter((c) => c.playerId !== meId).length;
  return (
    <section className="log">
      <div className="rail__sub log__head" role="tablist">
        <button role="tab" className="log__tab" data-rail-tab="log" aria-selected={tab === "log"} onClick={() => setTab("log")}>
          对局记录
        </button>
        <button role="tab" className="log__tab" data-rail-tab="chat" aria-selected={tab === "chat"} onClick={() => setTab("chat")}>
          聊天
          {unread > 0 && <span className="log__unread">{unread}</span>}
        </button>
        {tab === "log" && (
          <button className="log__mode" onClick={toggle} title={full ? "隐藏横置符文、让过等例行记录" : "显示包括例行步骤在内的全部记录"}>
            {full ? "全部" : "关键"}
          </button>
        )}
      </div>
      {tab === "log" ? <Log entries={state.log} objects={objects} meId={meId} oppId={Object.keys(snapshot.players).find((id) => id !== meId)} full={full} /> : <Chat lines={state.chat} snapshot={snapshot} meId={meId} draft={draft} focus={focusChat} />}
    </section>
  );
}

function useLogFollow(change: unknown, tolerance = 1) {
  const { box, onScroll, away, jumpToEnd } = useFollow<HTMLDivElement>(change, tolerance);
  const jump = (
    <button
      className="log__jump"
      aria-label="回到最新"
      title="回到最新"
      onClick={jumpToEnd}
    >
      <svg viewBox="0 0 16 16" width="14" height="14" aria-hidden fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round">
        <path d="M8 3v9M4 8.5L8 12.5l4-4" />
      </svg>
    </button>
  );
  return { box, onScroll, jump: away ? jump : null };
}

function Chat({ lines, snapshot, meId, draft, focus }: { lines: ClientState["chat"]; snapshot: Snapshot; meId: string; draft: ChatDraft; focus: number }) {
  const { box, onScroll, jump } = useLogFollow(lines.at(-1)?.id);
  // As in the record, the computer's generated handle reads as "电脑" in practice.
  const bot = usePractice() ? practiceHandle() : null;
  const nameOf = useNameOf();
  const who = (id: string) => (id === meId ? "你" : id === bot ? "电脑" : snapshot.players[id] ? nameOf(id) : id);
  return (
    <div className="chat">
      <div className="log__pane">
        <div className="log__scroll" ref={box} onScroll={onScroll}>
          <ol className="chat__lines">
            {lines.map((c) => (
              <li key={c.id} className={`chat__line ${c.playerId === meId ? "is-me" : "is-opp"}`}>
                <span className="chat__who">{who(c.playerId)}</span>
                {c.text}
              </li>
            ))}
          </ol>
        </div>
        {jump}
      </div>
      <ChatBox draft={draft} focus={focus} />
    </div>
  );
}

/** The game record: the table rail shows it live, and a replay shows the frames up to the one on screen. */
export function Log({
  entries,
  objects,
  meId,
  oppId,
  full,
  watching,
}: {
  entries: ClientState["log"];
  objects: Record<string, GameObject>;
  meId: string;
  oppId?: string;
  full: boolean;
  /** Read by someone watching: the lower seat (`meId`) goes by its nickname too, not as "你". */
  watching?: boolean;
}) {
  const pattern = useMemo(() => {
    const ids = Object.keys(objects).filter((id) => objects[id]?.cardNo).sort((a, b) => b.length - a.length);
    if (!ids.length) return null;
    return new RegExp(ids.map((id) => id.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")).join("|"), "g");
  }, [objects]);
  // Player handles read as "你" for this player and as the nickname for the opponent.
  const me = useMemo(() => handleIn(meId, !watching), [meId, watching]);
  const meName = useDisplayName(watching ? meId : null);
  // In practice the computer's generated handle reads as "电脑".
  const practice = usePractice();
  const bot = useMemo(() => {
    const handle = practice ? practiceHandle() : null;
    return handle ? handleIn(handle, true) : null;
  }, [practice]);
  const oppNick = useDisplayName(practice ? null : oppId);
  const opp = useMemo(() => (oppId && oppNick && oppNick !== oppId ? handleIn(oppId) : null), [oppId, oppNick]);
  const byName = useMemo(() => {
    const map = new Map<string, { cardNo: string; objectId: string }>();
    for (const [objectId, o] of Object.entries(objects)) if (o?.cardNo) map.set(cardName(o.cardNo), { cardNo: o.cardNo, objectId });
    return map;
  }, [objects]);
  // A payment line says what was paid and with which runes, which the taps and recycles it replaces do not.
  const shown = full ? entries : entries.filter((e) => !e.settled && (!ROUTINE.has(e.kind) || itemised(e.pay)));
  // Lines from one server message (one tick) belong to one action; its procedural steps fold under it.
  const [opened, setOpened] = useState<Set<number>>(new Set());
  const rows = useMemo(() => {
    const lines = compact(shown);
    const out: { entry: ClientState["log"][number]; count: number; first: boolean; more?: { tick: number; n: number } }[] = [];
    for (let i = 0; i < lines.length; ) {
      const tick = lines[i].entry.tick;
      let j = i;
      while (j < lines.length && lines[j].entry.tick === tick) j++;
      const group = lines.slice(i, j);
      const open = full || opened.has(tick);
      const visible = group.filter((l, k) => k === 0 || open || !PROCEDURAL.has(l.entry.kind));
      const lead = out.length;
      visible.forEach((l, k) => out.push({ ...l, first: k === 0 }));
      // The fold sits on the action's first line, which is short; a payment line under it is already full.
      if (group.length > visible.length || (opened.has(tick) && group.some((l, k) => k > 0 && PROCEDURAL.has(l.entry.kind))))
        out[lead].more = { tick, n: group.length - visible.length };
      i = j;
    }
    return out;
  }, [shown, full, opened]);
  const { box, onScroll, jump } = useLogFollow(`${rows.length}:${entries[entries.length - 1]?.id}:${full}`, 24);
  return (
    <div className="log__pane">
      <div className="log__scroll" ref={box} onScroll={onScroll}>
      <ol>
        {rows.map(({ entry, count, first, more }) => {
          const named = renameIn(readable(entry.text, objects, pattern), me, watching ? meName : "你");
          const text = bot ? renameIn(named, bot, "电脑") : opp ? renameIn(named, opp, oppNick) : named;
          // Each side's lines carry its colour down their left edge (yours brass, the opponent's glacier).
          const side = entry.actor ? (entry.actor === meId ? " is-me" : " is-opp") : "";
          // A new turn starts a new block in the record.
          if (entry.kind === "TURN_PLAYER_ADVANCED")
            return (
              <li key={entry.id} className={`log__turn${side}`}>
                {text.replace(/^回合推进至\s*/, "")}的回合
              </li>
            );
          return (
            <li key={entry.id} className={`log__item log__item--${entry.tone}${side}${first ? " log__item--lead" : ""}`}>
              <LogIcon action={actionOf(entry.kind, entry.tone)} />
              <span className="log__text">
                {itemised(entry.pay) ? <PaymentText pay={entry.pay} objects={objects} /> : <LogText text={text} refs={entry.refs} byName={byName} />}
                {entry.cards && <RevealedCards cards={entry.cards} />}
                {count > 1 && <span className="log__count">×{count}</span>}
                {more && (
                  <button
                    className="log__more"
                    onClick={() =>
                      setOpened((cur) => {
                        const next = new Set(cur);
                        if (more.n > 0) next.add(more.tick);
                        else next.delete(more.tick);
                        return next;
                      })
                    }
                  >
                    {more.n > 0 ? `…${more.n} 步` : "收起"}
                  </button>
                )}
              </span>
            </li>
          );
        })}
      </ol>
      </div>
      {jump}
    </div>
  );
}
