export const PALETTE = ["#3451D1", "#C2410C", "#0F766E", "#7C3AED", "#B7791F", "#BE185D"];

/** The next new category's color, so that neighbours differ. */
export const nextColor = (categoryCount: number) => PALETTE[categoryCount % PALETTE.length]!;

export function ColorDots({ value, onChange }: { value: string; onChange: (color: string) => void }) {
  return (
    <div className="color-row" role="radiogroup" aria-label="Rəng">
      {PALETTE.map((c) => (
        <button
          key={c}
          type="button"
          role="radio"
          aria-checked={c === value}
          aria-label={c}
          className={c === value ? "color-dot selected" : "color-dot"}
          style={{ background: c }}
          onClick={() => onChange(c)}
        />
      ))}
    </div>
  );
}
