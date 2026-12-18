import type { CardInfo } from "./types";

/**
 * Cards Riot has shown ahead of a set's release (cards-preview.json, built from data/official/preview). Only the
 * card gallery reads this file: the catalog every deck, sealed pool, practice and game draws on never holds them.
 */
export type PreviewSet = { code: string; number: number; cards: Record<string, CardInfo> };

let loading: Promise<PreviewSet[]> | null = null;

/** The preview sets, fetched once; a failed fetch gives none and the next gallery visit tries again. */
export function loadPreviewSets(): Promise<PreviewSet[]> {
  loading ??= fetch(`${import.meta.env.BASE_URL}cards-preview.json`)
    .then((r) => (r.ok ? r.json() : Promise.reject(new Error(`cards-preview.json ${r.status}`))))
    .then((data: { sets?: PreviewSet[] }) =>
      (data.sets ?? []).map((set) => ({
        ...set,
        // Images are copied beside the file, so they are relative to the site's base.
        cards: Object.fromEntries(Object.entries(set.cards).map(([no, c]) => [no, c.image ? { ...c, image: `${import.meta.env.BASE_URL}${c.image}` } : c])),
      })),
    )
    .catch(() => {
      loading = null;
      return [];
    });
  return loading;
}
