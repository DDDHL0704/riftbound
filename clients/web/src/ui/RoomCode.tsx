import { useEffect, useRef, useState } from "react";

/**
 * Copies `text`. The clipboard API needs a secure page, which a LAN or Tailscale address over plain http is not;
 * there the old copy command still works through a hidden text area.
 */
export async function copyText(text: string): Promise<boolean> {
  try {
    if (navigator.clipboard && window.isSecureContext) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch {
    // Refused (no permission, page not focused): try the old way.
  }
  const area = document.createElement("textarea");
  area.value = text;
  area.setAttribute("readonly", "");
  area.style.cssText = "position:fixed;top:0;left:0;opacity:0;pointer-events:none";
  const focused = document.activeElement as HTMLElement | null;
  document.body.appendChild(area);
  area.select();
  let done = false;
  try {
    done = document.execCommand("copy");
  } catch {
    done = false;
  }
  area.remove();
  focused?.focus?.();
  return done;
}

/** Selects the shown code, so the player can copy it by hand when the browser allows neither way. */
function selectText(el: Element | null) {
  const selection = window.getSelection();
  if (!el || !selection) return;
  const range = document.createRange();
  range.selectNodeContents(el);
  selection.removeAllRanges();
  selection.addRange(range);
}

/** The room code; a click copies it, and 已复制 stands in its place for a moment. */
export function RoomCode({ code, className }: { code: string; className?: string }) {
  const [copied, setCopied] = useState(false);
  const textRef = useRef<HTMLSpanElement>(null);
  useEffect(() => {
    if (!copied) return;
    const t = window.setTimeout(() => setCopied(false), 1400);
    return () => window.clearTimeout(t);
  }, [copied]);
  return (
    <button
      type="button"
      className={`roomcode${className ? ` ${className}` : ""}${copied ? " is-copied" : ""}`}
      title="复制房间号"
      onClick={async () => {
        if (await copyText(code)) setCopied(true);
        else selectText(textRef.current);
      }}
    >
      {/* The text is the code alone (scripts read it); 已复制 is drawn over it by CSS. */}
      <span className="roomcode__text" ref={textRef}>
        {code}
      </span>
      {/* For screen readers: the live region stays put and only its words change. */}
      <span className="roomcode__status" role="status">
        {copied ? "已复制房间号" : ""}
      </span>
    </button>
  );
}
