import { TIER_FLOORS, tierClass } from "../game/profile";

/**
 * A season's rating as a line, oldest match on the left. The SVG stretches to the box, so its strokes keep their
 * width with non-scaling-stroke and every label is HTML laid over it by percentage. Tier floors inside the range
 * are dashed and named in the right gutter, beside the current rating at the line's end.
 */
export function RatingChart({ points }: { points: number[] }) {
  const lo = Math.min(...points);
  const hi = Math.max(...points);
  const pad = Math.max(12, (hi - lo) * 0.18);
  const [min, max] = [lo - pad, hi + pad];
  const x = (i: number) => (i / (points.length - 1)) * 100;
  const y = (r: number) => ((max - r) / (max - min)) * 100;
  const line = points.map((r, i) => `${x(i)},${y(r)}`).join(" ");
  const floors = TIER_FLOORS.filter(([r]) => r > min && r < max);
  const last = points[points.length - 1];
  // Tier names share the right gutter with the current rating; one too close to it gives way.
  const named = floors.filter(([r]) => Math.abs(y(r) - y(last)) > 14);
  return (
    <div className="rating-chart" role="img" aria-label={`段位分从 ${points[0]} 到 ${last}`}>
      <svg viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden>
        <defs>
          <linearGradient id="rating-fill" x1="0" x2="0" y1="0" y2="1">
            <stop offset="0" stopColor="var(--brass)" stopOpacity="0.32" />
            <stop offset="1" stopColor="var(--brass)" stopOpacity="0" />
          </linearGradient>
        </defs>
        {floors.map(([r]) => (
          <line key={r} className="rating-chart__floor" x1="0" x2="100" y1={y(r)} y2={y(r)} />
        ))}
        <polygon points={`0,100 ${line} 100,100`} fill="url(#rating-fill)" />
        <polyline className="rating-chart__line" points={line} />
      </svg>
      {named.map(([r, tier]) => (
        <span key={r} className={`rating-chart__tier ${tierClass(tier)}`} style={{ top: `${y(r)}%` }}>
          {tier}
        </span>
      ))}
      <span className="rating-chart__dot" style={{ left: "100%", top: `${y(last)}%` }} />
      <b className="rating-chart__end" style={{ top: `${y(last)}%` }}>
        {last}
      </b>
    </div>
  );
}
