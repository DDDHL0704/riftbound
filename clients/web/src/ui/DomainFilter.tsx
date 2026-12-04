import { COLOR_HEX, isNeutralColor } from "../game/cards";
import type { CardInfo } from "../game/types";
import { DOMAIN_NAME, DOMAINS } from "./sealed/model";

type Props = { value: string[]; onChange: (value: string[]) => void; domains?: string[] };

/** One dot per domain; any number can be on, and none on shows everything. */
export function DomainFilter({ value, onChange, domains = DOMAINS }: Props) {
  return (
    <div className="domain-filter" role="group" aria-label="按颜色筛选">
      {domains.map((d) => {
        const on = value.includes(d);
        return (
          <button
            key={d}
            type="button"
            aria-pressed={on}
            aria-label={DOMAIN_NAME[d]}
            title={DOMAIN_NAME[d]}
            className={on ? "is-on" : ""}
            onClick={() => onChange(on ? value.filter((x) => x !== d) : [...value, d])}
          >
            <i style={{ background: COLOR_HEX[d] }} />
          </button>
        );
      })}
    </div>
  );
}

const domainsOf = (c?: CardInfo) => (c?.colors ?? []).filter((x) => !isNeutralColor(x));

/**
 * Whether a card passes the chosen domains. A deck card passes when every domain it needs is chosen,
 * so red + blue shows what a red-blue deck can play; colourless cards always pass. A legend sets the
 * domains instead of needing them, so it passes when it has any chosen domain.
 */
export function fitsDomains(c: CardInfo | undefined, chosen: string[], legend = false) {
  if (chosen.length === 0) return true;
  const own = domainsOf(c);
  return legend ? own.some((d) => chosen.includes(d)) : own.every((d) => chosen.includes(d));
}

/** The domains a legend allows, for offering only those dots once it is chosen. */
export const legendDomains = (legend?: CardInfo) => DOMAINS.filter((d) => domainsOf(legend).includes(d));
