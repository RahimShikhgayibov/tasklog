import { useState } from "react";
import { Link } from "react-router";
import { useAreas, useUpcomingPlans } from "../api/hooks";
import { areaTone } from "../lib/areas";
import { formatDayHeading, fromDateKey } from "../lib/dates";
import { timeMeta } from "../lib/plans";
import { byDay, readUpcomingOpen, saveUpcomingOpen } from "../lib/upcomingPlans";
import { AreaIcon } from "./AreaIcon";
import { ChevronRightIcon } from "./Icons";
import { planPath } from "./PlanMenu";

/** The next seven days of the courses and routines, folded. Not tasks yet, so nothing to tick: a row opens its plan. */
export function UpcomingPlans() {
  const { data: list = [] } = useUpcomingPlans();
  const { data: areas = [] } = useAreas();
  const [open, setOpen] = useState(readUpcomingOpen);
  if (list.length === 0) return null;

  const toggle = () => {
    setOpen(!open);
    saveUpcomingOpen(!open);
  };

  return (
    <section className="stack-16" aria-label="Planlardan">
      <button type="button" className="unplanned-line upcoming-plans" aria-expanded={open} onClick={toggle}>
        <span className="grow">Planlardan · {list.length}</span>
        <ChevronRightIcon size={16} />
      </button>
      {open
        ? byDay(list).map(([day, rows]) => (
            <div key={day} className="stack-8">
              <h2 className="section-title">{formatDayHeading(fromDateKey(day))}</h2>
              <div className="task-list">
                {rows.map((u) => {
                  const area = areas.find((a) => a.id === u.areaId);
                  return (
                    <Link key={u.planId} to={planPath({ id: u.planId, areaId: u.areaId })} className="upcoming-row" style={area && areaTone(area.color)}>
                      <span className="upcoming-time">{u.time}</span>
                      <span className="area-mark">{area ? <AreaIcon icon={area.icon} size={14} /> : null}</span>
                      <span className="upcoming-title">{u.title}</span>
                      <span className="upcoming-meta">{timeMeta(u)}</span>
                    </Link>
                  );
                })}
              </div>
            </div>
          ))
        : null}
    </section>
  );
}
