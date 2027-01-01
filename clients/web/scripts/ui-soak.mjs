// UI soak test: two isolated browser contexts play whole matches by clicking the web client
// only, choosing randomly among the actions it offers. It reports places where the server
// waits on a player but the page offers no control ("stuck"), server rejections and page errors.
//
//   npm run soak -- [pairs] [stepCap]      e.g. npm run soak -- 0-1,2-4 900
//   npm run soak -- bot <roomCode> [deck]  one visible-free seat joins a room and plays it out,
//                                          so a person can play the other seat by hand
//   npm run soak -- sealed [count] [bo1|bo3] [mix|<setCode>]
//                                          sealed rooms instead: both seats skip the packs, build a
//                                          legal deck from their pool by clicking, submit and play;
//                                          "mix" uses the lobby's default custom pack mix,
//                                          a set code (e.g. VEN) opens six packs of that set
//
// Needs the API (default http://127.0.0.1:5088) and this dev server (npm run dev) running:
// stuck detection reads the client state the dev build exposes as window.__rb (it never acts through it).
// Uses the system Chrome; set CHROME_PATH to use another Chromium build.
import fs from "node:fs";
import path from "node:path";
import { chromium } from "playwright-core";

const WEB = process.env.WEB_URL || "http://127.0.0.1:5176";
const OUT_DIR = path.resolve(process.env.SOAK_OUT || "soak-results");
const SEALED =
  process.argv[2] === "sealed"
    ? { count: Number(process.argv[3] || 2), bestOf: process.argv[4] === "bo3" ? 3 : 1, mix: process.argv[5] === "mix", set: process.argv[5] && process.argv[5] !== "mix" ? process.argv[5] : null }
    : null;
const API = process.env.API_URL || "http://127.0.0.1:5088";
const PAIRS = SEALED
  ? Array.from({ length: SEALED.count }, () => [-1, -1])
  : (process.argv[2] === "bot" ? "" : process.argv[2] || "0-1,2-4,3-9,5-10,6-7,8-0").split(",").map((p) => p.split("-").map(Number));
// A best-of-three plays up to three games in one run.
const STEP_CAP = SEALED ? 1200 * SEALED.bestOf : Number(process.argv[3] || 1200);
const SHOT_EVERY = Number(process.env.SOAK_SHOTS || 0);
const RELOAD_EVERY = Number(process.env.SOAK_RELOAD || 0);
const SHOT_TITLES = process.env.SOAK_SHOT_TITLES ? new RegExp(process.env.SOAK_SHOT_TITLES) : null;
const [VW, VH] = (process.env.SOAK_VIEW || "1440x900").split("x").map(Number);
// SOAK_MOBILE=1 emulates a touch device, which honours the page's viewport meta tag.
const CONTEXT = { viewport: { width: VW, height: VH }, ...(process.env.SOAK_MOBILE ? { isMobile: true, hasTouch: true } : {}) };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

// Runs inside the page: performs one UI action, returns a short label or null when nothing to do.
const STEP = async () => {
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const pick = (a) => a[Math.floor(Math.random() * a.length)];
  const vis = (el) => el && el.offsetParent !== null;
  const btns = (sel) => [...document.querySelectorAll(sel)].filter((b) => !b.disabled && vis(b));
  const title = document.querySelector(".rail__title")?.textContent ?? "";
  const turn = document.querySelector(".rail__turn")?.textContent ?? "";
  // Between games of a series the result waits for the next game instead of ending the run.
  const result = document.querySelector(".result");
  if (result) return result.textContent.includes("等待下一局") ? null : "RESULT";

  // Sealed setup between games: choose the play order, skip the packs, build, submit, ready.
  if (document.querySelector("main.sealed")) {
    const order = btns(".sealed__order .btn");
    if (order.length) {
      const b = pick(order);
      b.click();
      return "sealed:order-" + b.textContent;
    }
    const packs = btns(".packs__actions .btn").find((b) => b.textContent.includes("跳过") || b.textContent === "开始组牌");
    if (packs) {
      packs.click();
      return "sealed:packs";
    }
    const side = btns(".db__side .btn--primary");
    const ready = side.find((b) => b.textContent === "准备开战");
    if (ready) {
      ready.click();
      return "sealed:ready";
    }
    // The page reads the game number only to avoid submitting the same game twice.
    const game = window.__rb?.state?.snapshot?.series?.gameNumber ?? 1;
    const submit = side.find((b) => b.textContent === "提交卡组" || b.textContent.startsWith("用这副牌") || b.textContent.startsWith("沿用"));
    if (submit && window.__soakSubmitted !== game) {
      window.__soakSubmitted = game;
      submit.click();
      return "sealed:submit";
    }
    if (!document.querySelector(".db__problems") || window.__soakSubmitted === game) return null;
    const kind = (name) => [...document.querySelectorAll(".sb__kinds button")].find((t) => t.textContent === name);
    const count = (name) =>
      [...document.querySelectorAll(".sb__slot")]
        .find((s) => s.querySelector("span")?.textContent === name)
        ?.querySelector("b")
        ?.textContent.split("/")
        .map((n) => parseInt(n, 10)) ?? [0, 0];
    const main = kind("主牌");
    if (main) {
      main.click();
      await sleep(60);
      for (let tries = 0; tries < 300 && count("主牌")[0] < 25; tries++) {
        const open = [...document.querySelectorAll(".sb__pool .sb__card:not(.is-out):not(.is-warn):not([aria-disabled])")];
        if (!open.length) break;
        open[0].click();
        await sleep(20);
      }
      kind("符文").click();
      await sleep(60);
      btns(".sb__bar .chip").find((b) => b.textContent.includes("平均分配"))?.click();
      await sleep(60);
    }
    // A deck locked after a skipped opening shows only the battlefields, without the type tabs.
    kind("战场")?.click();
    await sleep(60);
    for (let tries = 0; tries < 6 && count("战场")[0] < count("战场")[1]; tries++) {
      // The blank battlefield never runs out.
      document.querySelector('.sb__pool .sb__card[aria-label^="空白战场"]')?.click();
      await sleep(40);
    }
    return "sealed:build";
  }
  // The first table in a fresh browser opens a tour; a player would read it and skip it.
  const skipGuide = [...document.querySelectorAll(".guide button")].find((b) => b.textContent === "跳过");
  if (skipGuide) {
    skipGuide.click();
    return "guide:skip";
  }

  // 1. A half-built selection on the board.
  const bar = document.querySelector(".pickbar:not(.pickbar--leaving)");
  if (bar) {
    const toggles = [...bar.querySelectorAll(".chip--toggle input")];
    const confirm = [...bar.querySelectorAll("button")].find((b) => b.textContent.startsWith("确认"));
    if (confirm) {
      for (const t of toggles) if (!t.checked && Math.random() < 0.15) t.click();
      if (confirm.disabled) {
        bar.querySelector(".pickbar__cancel").click();
        return "pick:cancel-unaffordable";
      }
      confirm.click();
      return "pick:confirm";
    }
    const chips = [...bar.querySelectorAll("button.chip")];
    const real = chips.filter((c) => c.textContent !== "不选");
    // Sometimes add another mover to a group move before choosing the destination.
    const peers = [...document.querySelectorAll(".side--me .card--legal, .field__row--me .card--legal")];
    if (bar.textContent.includes("一起移动") && peers.length && Math.random() < 0.4) {
      pick(peers).click();
      return "pick:group-add";
    }
    if (real.length) {
      pick(real).click();
      return "pick:choice";
    }
    const skip = chips.find((c) => c.textContent === "不选");
    if (skip) {
      skip.click();
      return "pick:skip";
    }
    const what = bar.querySelector(".pickbar__title")?.textContent + " / " + [...bar.querySelectorAll(".pickbar__hint")].map((h) => h.textContent).join(" ");
    bar.querySelector(".pickbar__cancel").click();
    return "pick:cancel-empty:" + what;
  }

  // While the opponent acts, the dock beside the hand says so (the rail shows no title then).
  if (title === "对局结束" || document.querySelector(".dock__wait")) return null;

  // 2. Sidebar panels for prompts that are not plain main actions.
  if (title === "起手调度") {
    const hand = [...document.querySelectorAll(".mulligan__card")];
    for (const c of hand) if (Math.random() < 0.3) c.click();
    await sleep(100);
    const b = btns(".mulligan .btn--primary")[0];
    b?.click();
    return b ? "mulligan:" + b.textContent : null;
  }
  if (title === "声明战斗" || (document.querySelector(".panel--battle") && Math.random() < 0.6)) {
    const chips = btns(".panel--battle button.chip");
    for (const c of chips) if (Math.random() < 0.5) c.click();
    for (const t of document.querySelectorAll(".panel--battle .chip--toggle input")) if (Math.random() < 0.2) t.click();
    await sleep(100);
    const b = btns(".panel--battle button.btn--primary")[0];
    if (b) {
      b.click();
      return "battle:declare" + (chips.length ? "+targets" : "");
    }
    return null;
  }
  if (title === "分配战斗伤害" || document.querySelector(".panel--damage")) {
    const b = btns(".panel--damage button.btn--primary")[0];
    b?.click();
    return b ? "damage:" + title : null;
  }
  if (title === "触发排序") {
    const ups = btns(".order__moves button");
    if (ups.length && Math.random() < 0.5) pick(ups).click();
    const b = btns(".decide .panel button.btn--primary")[0];
    b?.click();
    return b ? "order" : null;
  }
  if (title === "支付费用") {
    for (const t of document.querySelectorAll(".decide .panel .chip--toggle input")) if (Math.random() < 0.3) t.click();
    const options = btns(".decide .panel .btn");
    if (options.length) {
      const o = pick(options);
      o.click();
      return "pay:" + o.textContent;
    }
    return null;
  }
  // Cards, players or effects to pick, then a button to confirm. Known by its panel: its title says what is asked.
  if (document.querySelector(".panel--choice")) {
    // One card alone is taken or left with a button each.
    const answers = btns(".panel--choice .choice-answer .btn");
    if (answers.length) {
      const a = pick(answers);
      a.click();
      return "choice:" + title + "-" + a.textContent;
    }
    // What is not picked yet: a second click would take a pick back.
    const open = () => [...document.querySelectorAll(".panel--choice .card--legal, .panel--choice .chip[data-picks]:not(.chip--on), .panel--choice .option:not(.is-on)")];
    const confirm = () => btns(".panel--choice > .btn--primary")[0];
    // One at a time, as a pick can bring up others.
    for (const c of open())
      if (Math.random() < 0.5) {
        c.click();
        await sleep(40);
      }
    // Not enough picked yet: pick on until the button enables.
    for (let tries = 0; tries < 40 && !confirm() && open().length; tries++) {
      open()[0].click();
      await sleep(40);
    }
    const b = confirm();
    b?.click();
    return b ? "choice:" + title : null;
  }
  // A choice among cards: one click on a card answers it.
  const offered = [...document.querySelectorAll(".decide .rulechoice .choices__slot .card--legal")].filter(vis);
  if (offered.length && Math.random() < 0.7) {
    pick(offered).click();
    return "cards:" + title;
  }
  const generic = btns(".decide .panel .btn").filter((b) => !b.closest(".panel--battle,.panel--damage"));
  if (generic.length && title !== "主行动" && title !== "优先行动" && title !== "法术对决") {
    pick(generic).click();
    return "generic:" + title;
  }

  // Rune multi-select bar: run one of its actions.
  const runeButtons = btns(".runebar .btn");
  if (runeButtons.length) {
    const b = pick(runeButtons);
    b.click();
    return "runes:" + b.textContent.replace(/[+\d\s]+.*$/, "");
  }

  // 3. Board actions: tap runes, play cards, use abilities, move units.
  const runes = [...document.querySelectorAll(".runes .card--playable")].filter(vis);
  if (runes.length && title === "主行动" && Math.random() < 0.12) {
    runes.slice(0, 1 + Math.floor(Math.random() * runes.length)).forEach((r) => r.click());
    return "runes:select";
  }
  const actionable = [...document.querySelectorAll(".card--playable, .card--autopay")].filter((c) => vis(c) && !c.closest(".runes"));
  const mainTurn = title === "主行动" && turn.includes("你的回合");
  const reacting = title === "优先行动" || title === "法术对决";
  const tapAll = btns(".dock button").find((b) => b.textContent.startsWith("全部横置"));
  if (mainTurn && tapAll && Math.random() < 0.8) {
    tapAll.click();
    return "tap-all";
  }
  const chance = mainTurn ? 0.85 : reacting ? 0.3 : 0;
  if (actionable.length && Math.random() < chance) {
    const c = pick(actionable);
    c.click();
    await sleep(150);
    const items = [...document.querySelectorAll(".menu__item")].filter((b) => !b.classList.contains("menu__item--quiet"));
    if (items.length) {
      const item = pick(items);
      const label = item.textContent;
      item.click();
      return "act:" + label.replace(/\d+ ?(法力|符能|经验).*/, "").slice(0, 16);
    }
    // Units skip the menu and go straight into choosing where to move.
    if (document.querySelector(".pickbar:not(.pickbar--leaving)")) return "act:move";
    document.body.click();
  }
  // Cards usable from the graveyard or banishment sit behind the pile link.
  const live = btns(".piles__link--live");
  if (live.length && (mainTurn || reacting) && Math.random() < 0.7) {
    live[0].click();
    await sleep(150);
    const act = btns(".zoneview__card .btn")[0];
    if (act) {
      act.click();
      await sleep(150);
      if (document.querySelector(".menu__item")) pick([...document.querySelectorAll(".menu__item")]).click();
      return "act:pile";
    }
    btns(".zoneview__head .btn")[0]?.click();
  }
  // Dock labels may carry a hotkey hint after the text ("结束回合空格"), so match the start.
  const label = (b) => b.textContent.replace(/空格$/, "");
  const pass = btns(".dock button").find((b) => ["让过", "让过焦点", "跳过"].includes(label(b)));
  if (pass) {
    pass.click();
    return "pass:" + pass.textContent;
  }
  const end = btns(".dock button").find((b) => label(b) === "结束回合");
  if (end && mainTurn) {
    end.click();
    return "end-turn";
  }
  return null;
};

// Diagnostic read only: is the server waiting on this player for something? While an action is still being
// answered (a busy machine can take seconds) it is not; one that is never answered ends the run without a result.
const PENDING = () => {
  const st = window.__rb?.state;
  const p = st?.prompt;
  if (!p?.actionable || st.pending) return null;
  const enabled = (p.candidates ?? []).filter((c) => c.enabled && !["SURRENDER", "WAIT"].includes(c.action)).map((c) => c.action);
  return enabled.length ? { type: p.view?.type, enabled, promptId: p.promptId } : null;
};

// What a seat last sent and what came back, for the state saved when a run goes wrong: the page keeps quiet about a
// refusal of what it sends on its own, such as the deck.
const KEEP_SENT = () => {
  const sent = (window.__sent = []);
  let client;
  Object.defineProperty(window, "__rb", {
    get: () => client,
    set: (rb) => {
      client = rb;
      const submit = rb.submit;
      rb.submit = async function (cmd, ...rest) {
        const entry = { at: new Date().toISOString(), cmdType: cmd.cmdType, promptId: this.state.prompt?.promptId, answer: "none yet" };
        sent.push(entry);
        if (sent.length > 20) sent.shift();
        return (entry.answer = (await submit.call(this, cmd, ...rest)) ?? null);
      };
    },
  });
};

// Saves what a seat shows and what its page knows as <name>.png and <name>.json, and returns the picture's path.
async function save(page, name) {
  const shot = path.join(OUT_DIR, `${name}.png`);
  await page.screenshot({ path: shot }).catch(() => undefined);
  const state = await page
    .evaluate(() => {
      const { roomId, handle, phase, pending, toast, snapshot, prompt, log } = window.__rb.state;
      return {
        roomId,
        handle,
        phase,
        pending,
        toast,
        room: snapshot?.timing?.roomStatus,
        players: Object.values(snapshot?.players ?? {}).map(({ id, deckSubmitted, ready }) => ({ id, deckSubmitted, ready })),
        prompt,
        sent: window.__sent,
        log: log.slice(-20),
        buttons: [...document.querySelectorAll("button")].filter((b) => b.offsetParent).map((b) => b.textContent + (b.disabled ? " 禁用" : "")),
      };
    })
    .catch((e) => ({ unreadable: e.message }));
  fs.writeFileSync(path.join(OUT_DIR, `${name}.json`), JSON.stringify(state, null, 1));
  return shot;
}

// Every soak player is a fresh account, registered on the sign-in page.
async function login(page, handle) {
  await page.goto(WEB);
  await page.click('[data-auth="register"]');
  await page.fill('.login input[name="handle"]', handle);
  await page.fill('.login input[name="password"]', "soak-password");
  await page.fill('.login input[name="confirm"]', "soak-password");
  await page.click(".login button[type=submit]");
  await page.waitForSelector(".modebar", { timeout: 15000 });
}

// The lobby shows one way to play at a time: a mode card opens its options in the tray below.
const TRAY = ".tray__panel:not([hidden])";
const openMode = (page, id) => page.click(`#mode-${id}`);
// Decks are chosen in the lobby (the n-th once 换一套 lists them all); the room submits the chosen one on its own.
async function chooseDeck(page, n) {
  await page.click('.tray__decks button:text-is("换一套")');
  await page.locator(".tray__decks .deck").nth(n).click();
}
// Readying can lose a race with the other seat's deck going in (the prompt moves on, the click is refused as
// expired), so it is pressed again until the seat is ready. The second seat's press opens the table, which can keep
// a busy machine from answering for seconds: the seat is ready then and its button gone, so that is asked first.
async function readyUp(page) {
  for (const end = Date.now() + 60000; Date.now() < end; await sleep(250)) {
    const ready = await page.evaluate(() => {
      document.querySelector(".toast")?.click();
      const s = window.__rb?.state;
      return s?.snapshot?.players[s.handle]?.ready || s?.snapshot?.timing.roomStatus === "IN_PROGRESS";
    });
    if (ready) return;
    await page.click('button:text-is("准备开战")', { timeout: 2000 }).catch(() => undefined);
  }
  throw new Error("seat never readied");
}
async function joinRoom(page, code, deck) {
  await openMode(page, "friend");
  if (deck !== undefined) await chooseDeck(page, deck);
  await page.fill(".lobby__code .input", code);
  await page.click(".lobby__code button[type=submit]");
}

// Default setup: a constructed room, each seat picks a preconstructed deck in the lobby and readies.
// SOAK_OPENING picks the friend-room opening by its chip label (e.g. 后手洞察); a city room confirms
// only after both decks are in, so every seat submits before any seat readies.
async function constructedSetup(pages, [a, b]) {
  await openMode(pages[0], "friend");
  await chooseDeck(pages[0], a);
  if (process.env.SOAK_OPENING) await pages[0].click(`${TRAY} [role=radio]:text-is("${process.env.SOAK_OPENING}")`);
  await pages[0].click(`${TRAY} button:text-is("创建房间")`);
  await pages[0].waitForSelector(".setup__code");
  const code = await pages[0].textContent(".setup__code");
  await joinRoom(pages[1], code, b);
  for (const p of pages) await readyUp(p);
}

// Sealed: the host creates the room from the lobby options; the rest happens in STEP.
async function sealedSetup(pages) {
  await openMode(pages[0], "sealed");
  if (SEALED.mix) await pages[0].click(`${TRAY} button[role=radio]:text-is("自由组合")`);
  if (SEALED.set) {
    const sets = await (await fetch(`${API}/sealed/sets`)).json();
    const name = sets.find((s) => s.setCode === SEALED.set)?.name;
    if (!name) throw new Error(`sealed set ${SEALED.set} is not open on the server`);
    await pages[0].click(`${TRAY} button[role=radio]:text-is("${name}")`);
  }
  if (SEALED.bestOf === 3) await pages[0].click(`${TRAY} button[role=radio]:text-is("三局两胜")`);
  await pages[0].click(`${TRAY} button:text-is("创建现开房间")`);
  await pages[0].waitForSelector(".setup__code");
  const code = await pages[0].textContent(".setup__code");
  await joinRoom(pages[1], code);
  await pages[1].waitForSelector("main.sealed");
}

async function playMatch(browser, a, b, idx) {
  const report = { pair: [a, b], stuck: [], rejections: [], pageErrors: [], actions: {}, titles: {}, steps: 0, result: null };
  const ctxs = [await browser.newContext(CONTEXT), await browser.newContext(CONTEXT)];
  const pages = await Promise.all(ctxs.map((c) => c.newPage()));
  // Tally the floating feedback marks (damage / destroy / score) the page shows during the match.
  for (const p of pages) {
    await p.addInitScript(KEEP_SENT);
    await p.addInitScript(() => {
      window.__fx = {};
      new MutationObserver((records) => {
        for (const r of records)
          for (const n of r.addedNodes) {
            if (!(n instanceof HTMLElement)) continue;
            // The first mark arrives inside a newly added container, so look inside added nodes too.
            const marks = n.classList.contains("fx__item") ? [n] : [...n.querySelectorAll(".fx__item")];
            for (const m of marks) {
              const kind = [...m.classList].find((c) => c.startsWith("fx__item--"))?.slice(10) ?? "other";
              window.__fx[kind] = (window.__fx[kind] ?? 0) + 1;
            }
          }
        // Opponent objects that light up after arriving somewhere new.
        for (const r of records)
          if (r.type === "attributes" && r.target instanceof HTMLElement && r.target.classList.contains("card--recent") && !String(r.oldValue).includes("card--recent"))
            window.__fx.recent = (window.__fx.recent ?? 0) + 1;
      }).observe(document, { childList: true, subtree: true, attributes: true, attributeFilter: ["class"], attributeOldValue: true });
    });
  }
  pages.forEach((p, i) => {
    p.on("pageerror", (e) => report.pageErrors.push(`${i}: ${e.message}`));
    p.on("console", (m) => m.type() === "error" && !/Failed to load resource/.test(m.text()) && report.pageErrors.push(`${i} console: ${m.text().slice(0, 200)}`));
  });
  await playOut(pages, idx, report).catch(async (e) => {
    report.crash = e.message;
    for (const [i, p] of pages.entries()) await save(p, `crash-${idx}-${i}`);
  });
  await Promise.all(ctxs.map((c) => c.close()));
  return report;
}

/** The result of the whole match, as STEP tells it, once this seat's page shows it; null if it does not. */
const resultAt = (p) =>
  p
    .waitForFunction(() => [document.querySelector(".result")?.textContent].find((text) => text && !text.includes("等待下一局")), null, { timeout: 15000 })
    .then((text) => text.jsonValue(), () => null);

// From the sign-in page to the result, told in the report as it goes.
async function playOut(pages, idx, report) {
  const names = [`s${idx}a${Date.now() % 1e5}`, `s${idx}b${Date.now() % 1e5}`];
  await login(pages[0], names[0]);
  await login(pages[1], names[1]);
  await (SEALED ? sealedSetup(pages) : constructedSetup(pages, report.pair));

  const idle = [0, 0];
  const t0 = Date.now();
  while (report.steps < STEP_CAP && Date.now() - t0 < 12 * 60 * 1000 * (SEALED?.bestOf ?? 1)) {
    let acted = false;
    for (let i = 0; i < 2; i++) {
      const p = pages[i];
      const label = await p.evaluate(STEP).catch((e) => "EVAL_ERR " + e.message.slice(0, 120));
      if (process.env.SOAK_LOG)
        for (const t of await p.$$eval(".log__item", (els) => els.map((e) => e.textContent ?? "")).catch(() => []))
          (report.logLines ??= new Set()).add(t.replace(/×\d+$/, ""));
      if (label === "RESULT") {
        report.result = await p.evaluate(() => document.querySelector(".result")?.textContent ?? null);
        if (SHOT_EVERY) await p.screenshot({ path: path.join(OUT_DIR, `result-${idx}.png`) });
        break;
      }
      const title = await p.evaluate(() => document.querySelector(".rail__title")?.textContent ?? "");
      if (title) report.titles[title] = (report.titles[title] ?? 0) + 1;
      // SOAK_SHOT_TITLES="分配战斗伤害|触发排序" saves the first time each matching prompt shows up.
      if (SHOT_TITLES && SHOT_TITLES.test(title) && report.titles[title] === 1)
        await p.screenshot({ path: path.join(OUT_DIR, `prompt-${idx}-${title}.png`) });
      if (label) {
        acted = true;
        idle[i] = 0;
        report.steps++;
        const key = label.split(":")[0] + ":" + (label.split(":")[1] ?? "");
        if (label.startsWith("pick:cancel-empty")) (report.emptyPicks ??= []).push(label.slice(18));
        report.actions[key] = (report.actions[key] ?? 0) + 1;
        await sleep(250);
        // SOAK_RELOAD=n reloads this seat's page every n actions: the tab must rejoin its seat and play on.
        if (RELOAD_EVERY && report.steps % RELOAD_EVERY === 0) {
          await p.reload();
          // That action may have been the match's last: the page then opens the lobby, and the other seat shows the result.
          const back = await p.waitForSelector(".table, main.sealed, .lobby-shell", { timeout: 15000 }).catch(() => null);
          const lobby = await back?.evaluate((e) => e.matches(".lobby-shell"));
          if (lobby) report.result = await resultAt(pages[1 - i]);
          if (!back || (lobby && !report.result)) report.rejections.push({ player: i, after: "reload", toast: "未能回到对局" });
          report.reloads = (report.reloads ?? 0) + 1;
        }
        // SOAK_SHOTS=n saves both seats every n actions, for reviewing the table by eye.
        if (SHOT_EVERY && report.steps % SHOT_EVERY === 0)
          for (const [j, q] of pages.entries()) await q.screenshot({ path: path.join(OUT_DIR, `view-${idx}-${String(report.steps).padStart(4, "0")}-${j}.png`) });
        const toast = await p.evaluate(() => {
          const t = document.querySelector(".toast");
          const text = t?.textContent ?? null;
          t?.click();
          return text;
        });
        // An opponent action landing while this click was in flight expires the prompt; that is a
        // legitimate race, reported apart from real rejections.
        if (toast && (toast.includes("行动窗口已更新") || toast.includes("行动窗口已过期"))) report.races = (report.races ?? 0) + 1;
        else if (toast && toast.startsWith("费用不足")) {
          report.unaffordable = (report.unaffordable ?? 0) + 1;
          (report.unaffordableAfter ??= []).push(`${label} → ${toast}`.slice(0, 120));
        }
        else if (toast) report.rejections.push({ player: i, after: label, title, toast });
      } else {
        const pending = await p.evaluate(PENDING);
        if (pending) {
          idle[i]++;
          if (idle[i] === 8) {
            // The sealed setup has no rail; its sidebar and button states say what the seat was offered.
            const panel = await p.evaluate(() => {
              const side = document.querySelector(".decide__body, .db__side, .sealed__order, .packs__actions");
              const buttons = [...(side?.querySelectorAll("button") ?? [])].filter((b) => b.className.includes("btn")).map((b) => `[${b.textContent}${b.disabled ? " 禁用" : ""}]`);
              return `${side?.textContent?.slice(-160) ?? ""} ${buttons.join("")} pending=${window.__rb?.state?.pending}`;
            });
            const shot = await save(p, `stuck-${idx}-${i}-${report.stuck.length}`);
            report.stuck.push({ player: i, title, pending, panel: panel?.slice(-400), shot });
          }
        } else idle[i] = 0;
      }
    }
    if (report.result) break;
    if (!acted) await sleep(300);
    if (idle[0] >= 8 && idle[1] >= 8) break;
    if (report.stuck.length >= 3) break;
  }
  report.seconds = Math.round((Date.now() - t0) / 1000);
  // SOAK_EVAL=file.js runs that script in both seats when the match stops, e.g. to measure layout.
  if (process.env.SOAK_EVAL) {
    const code = fs.readFileSync(process.env.SOAK_EVAL, "utf8");
    report.eval = await Promise.all(pages.map((q) => q.evaluate(code).catch((e) => String(e))));
    if (SHOT_EVERY) for (const [j, q] of pages.entries()) await q.screenshot({ path: path.join(OUT_DIR, `eval-${idx}-${j}.png`) });
  }
  if (report.logLines) report.logLines = [...report.logLines].sort();
  report.fx = await pages[0].evaluate(() => window.__fx).catch(() => null);
  report.score = await pages[0].$$eval(".spine__score", (els) => els.map((e) => e.textContent)).catch(() => null);
}

async function playBot(browser, code, deck) {
  const ctx = await browser.newContext(CONTEXT);
  const page = await ctx.newPage();
  page.on("pageerror", (e) => console.log("page error:", e.message));
  await login(page, `bot${Date.now() % 1e5}`);
  await joinRoom(page, code, deck);
  await readyUp(page);
  console.log(`bot joined ${code} with deck ${deck}`);
  for (;;) {
    const label = await page.evaluate(STEP).catch((e) => "EVAL_ERR " + e.message.slice(0, 120));
    if (label === "RESULT") break;
    if (label) {
      console.log(label);
      // Slow enough for the person at the other seat to follow along.
      await sleep(900);
      await page.evaluate(() => document.querySelector(".toast")?.click());
    } else await sleep(400);
  }
  console.log("match over:", await page.textContent(".result").catch(() => ""));
  await ctx.close();
}

fs.mkdirSync(OUT_DIR, { recursive: true });
const browser = await chromium.launch(
  process.env.CHROME_PATH ? { executablePath: process.env.CHROME_PATH, headless: true } : { channel: "chrome", headless: true },
);
if (process.argv[2] === "bot") {
  await playBot(browser, process.argv[3], Number(process.argv[4] ?? 1));
  await browser.close();
  process.exit(0);
}
const reports = [];
for (const [i, [a, b]] of PAIRS.entries()) {
  const r = await playMatch(browser, a, b, i).catch((e) => ({ pair: [a, b], crash: e.message }));
  reports.push(r);
  console.log(
    JSON.stringify({
      pair: r.pair,
      result: r.result,
      steps: r.steps,
      stuck: r.stuck?.length,
      rejections: r.rejections?.length,
      races: r.races,
      reloads: r.reloads,
      unaffordable: r.unaffordable,
      pageErrors: r.pageErrors?.length,
      fx: r.fx,
      crash: r.crash,
    }),
  );
  fs.writeFileSync(path.join(OUT_DIR, "report.json"), JSON.stringify(reports, null, 1));
}
await browser.close();
const failed = reports.some((r) => r.crash || r.stuck?.length || r.rejections?.length || r.pageErrors?.length || !r.result);
console.log(failed ? `Problems found; details in ${OUT_DIR}/report.json` : "All matches finished without problems.");
process.exit(failed ? 1 : 0);
