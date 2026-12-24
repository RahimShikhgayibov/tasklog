import { Link } from "react-router";
import type { Plan } from "../api/types";
import { isDoneToday, scheduleText } from "../lib/plans";
import { FlameIcon } from "./Icons";
import { PlanCells } from "./PlanCells";
import { planPath } from "./PlanMenu";

/** An area's routines, one row each; a press on a row opens its detail. */
export function Routines({ routines, selectedId }: { routines: Plan[]; selectedId?: string }) {
  if (routines.length === 0) return null;
  return (
    <section className="area-today" aria-labelledby="routines">
      <div className="area-today-head routines-head">
        <h2 id="routines">Rutinlər</h2>
        <span>son 14 gün</span>
      </div>
      {routines.map((p) => (
        <Link
          key={p.id}
          to={planPath(p)}
          className={`routine-row${p.id === selectedId ? " selected" : ""}${p.status === "Paused" ? " paused" : ""}`}
          aria-current={p.id === selectedId ? "true" : undefined}
        >
          <span className="routine-main">
            <span className="routine-title">{p.title}</span>
            <span className="routine-schedule">
              {scheduleText(p)}
              {p.status === "Paused" ? " · fasilədə" : isDoneToday(p) ? " · bu gün edildi" : ""}
            </span>
          </span>
          <PlanCells cells={p.last14 ?? []} className="routine-cells" />
          <span className="routine-streak">
            <FlameIcon size={13} /> {p.stats.streak} gün
          </span>
        </Link>
      ))}
    </section>
  );
}
