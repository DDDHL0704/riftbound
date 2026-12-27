/**
 * Gives every printing of a card the tags of all of them. The catalog leaves some out (薇恩·追猎者 is a 哨兵 on
 * SFD·223 and nothing on OGN·035), and a search looks at one printing, which would miss the card.
 */
export function shareTags(cards) {
  const tags = new Map();
  const key = (c) => `${c.name}|${c.sub ?? ""}`;
  for (const c of Object.values(cards)) {
    if (!c.tag) continue;
    if (!tags.has(key(c))) tags.set(key(c), new Set());
    for (const tag of c.tag.split("|")) tags.get(key(c)).add(tag);
  }
  for (const c of Object.values(cards)) if (tags.has(key(c))) c.tag = [...tags.get(key(c))].join("|");
}
