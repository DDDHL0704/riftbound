import { OPENING_HINT, OPENING_LABEL, OPENING_RULES, type OpeningRule } from "../game/opening";

/** A row of mutually exclusive options read as one control; the third entry of an option is its hover hint. */
export function Seg<T extends string | number>({
  label,
  value,
  options,
  disabled,
  onChange,
}: {
  label: string;
  value: T;
  options: readonly (readonly [T, string, string?])[];
  disabled?: boolean;
  onChange: (value: T) => void;
}) {
  return (
    <div className="seg" role="radiogroup" aria-label={label}>
      {options.map(([v, text, hint]) => (
        <button key={String(v)} type="button" role="radio" aria-checked={v === value} className="seg__opt" title={hint} disabled={disabled} onClick={() => onChange(v)}>
          {text}
        </button>
      ))}
    </div>
  );
}

export function BestOfPicker({ value, onChange }: { value: 1 | 3; onChange: (bestOf: 1 | 3) => void }) {
  return (
    <Seg<1 | 3>
      label="赛制"
      value={value}
      options={[
        [1, "单局"],
        [3, "三局两胜"],
      ]}
      onChange={onChange}
    />
  );
}

/** The opening a new constructed room uses; the three test modes say what they change on hover. */
export function RulePicker({ value, onChange }: { value: OpeningRule; onChange: (rule: OpeningRule) => void }) {
  // Beside the three city variants, "standard opening" reads better here than the shared label.
  return <Seg label="开局规则" value={value} options={OPENING_RULES.map((r) => [r, r === "STANDARD" ? "标准开局" : OPENING_LABEL[r], OPENING_HINT[r]] as const)} onChange={onChange} />;
}

/** An on/off setting, drawn as a sliding switch. */
export function Switch({ checked, disabled, onChange }: { checked: boolean; disabled?: boolean; onChange?: (on: boolean) => void }) {
  return <input type="checkbox" role="switch" className="switch" checked={checked} disabled={disabled} onChange={(e) => onChange?.(e.target.checked)} />;
}
