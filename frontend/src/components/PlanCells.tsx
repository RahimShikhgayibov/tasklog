import type { PlanCell } from "../api/types";
import { cellsText } from "../lib/plans";

/** A course's strip or a routine's last 14 days, one square each. */
export function PlanCells({ cells, className }: { cells: PlanCell[]; className: string }) {
  return (
    <div className={className} role="img" aria-label={cellsText(cells)}>
      {cells.map((cell, i) => (
        <span key={i} className={`cell ${cell}`} />
      ))}
    </div>
  );
}

/** How much of a course is done. The numbers are beside it. */
export function PlanProgress({ done, length }: { done: number; length: number }) {
  return (
    <div className="plan-progress" aria-hidden="true">
      <div style={{ width: `${(done / length) * 100}%` }} />
    </div>
  );
}
