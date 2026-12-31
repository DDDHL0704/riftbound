/*
 * The last error that took the page down (ErrorPage), kept until a report carries it to the admins. Every tab reads it:
 * where one fails again on each reload, the report comes from another. The admins may sit across the table, so it names
 * no card and nothing that was typed: which error it was, and where in the code.
 */

const KEY = "riftbound.web.pageError";
/** The server takes this many characters of a report, the player's own words and what goes with them together. */
export const REPORT_LIMIT = 500;

/**
 * The id a report goes out under, one for each text: the server keeps the first report of an id and answers a second
 * with "received", so the same text sent again after a drop is not kept twice, and a changed one is not lost.
 */
export function reportId(sent: Map<string, string>, text: string) {
  let id = sent.get(text);
  // randomUUID needs a secure page, and the play server is plain http.
  if (!id) sent.set(text, (id = Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) => b.toString(16).padStart(2, "0")).join("")));
  return id;
}

/** The first places in a stack, a file named once for all of its own: "index-Ab12.js:40:1234 < 40:88". */
function places(stack: string, count: number) {
  let last = "";
  return [...stack.matchAll(/([\w.-]+\.(?:js|tsx?))(?:\?[^:\s)]*)?:(\d+:\d+)/g)]
    .slice(0, count)
    .map(([, file, at]) => (file === last ? at : `${(last = file)}:${at}`))
    .join(" < ");
}

/**
 * An error in one line: what it says, where it was thrown and in which components. Its words may hold more than names of
 * the code, a card's id where that was the key ("reading '甲-MAIN-OGN-001-298-3'"): only plain names stay in quotes, and
 * any word put together like an id or a card number (OGN·001/298) goes. A SyntaxError quotes what was being read, quotes
 * and all.
 */
export function describeError(error: unknown, components = "") {
  const { name, message, stack } = error instanceof Error ? error : { name: "Error", message: `thrown ${typeof error}`, stack: "" };
  const said =
    name === "SyntaxError"
      ? message.replace(/["'`].*["'`]/s, "…")
      : message.replace(/(["'`])(.*?)\1/gs, (quoted, _, inner) => (/^[\w$]{1,40}$/.test(inner) ? quoted : "'…'"));
  const words = said
    .replace(/[^\s'"`]*[\p{L}\d][-·/][\p{L}\d][^\s'"`]*/gu, "…")
    .replace(/\s+/g, " ")
    .slice(0, 160);
  const [thrown, drawn] = [places(stack ?? "", 3), places(components, 2)];
  return `${name}: ${words}${thrown && ` @ ${thrown}`}${drawn && ` in ${drawn}`}`;
}

export function rememberPageError(error: unknown, components?: string | null) {
  try {
    localStorage.setItem(KEY, `${new Date().toISOString().slice(0, 16)}Z ${describeError(error, components ?? "")}`);
  } catch {
    /* storage unavailable: a report goes without it */
  }
}

export function pageError() {
  try {
    return localStorage.getItem(KEY);
  } catch {
    return null;
  }
}

export function forgetPageError() {
  try {
    localStorage.removeItem(KEY);
  } catch {
    /* nothing was kept */
  }
}

/** A report's text with the page's error under it, as much of that as fits. */
export function withPageError(text: string, error = pageError()) {
  const room = Math.max(0, REPORT_LIMIT - [...text].length);
  const added = error ? [...`\n［页面出错］${error}`].slice(0, room).join("") : "";
  return added.length > 40 ? text + added : text;
}
