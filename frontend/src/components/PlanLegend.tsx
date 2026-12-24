import type { Area, Task } from "../api/types";
import { areaTone, mostPlanTasks } from "../lib/areas";

/** What the two looks in the day grid mean; only on a day with tasks of courses or routines. */
export function PlanLegend({ tasks, areaOf }: { tasks: Task[]; areaOf: (task: Task) => Area | undefined }) {
  if (!tasks.some((t) => t.planId)) return null;
  const area = mostPlanTasks(tasks, areaOf);
  return (
    <div className="grid-legend" style={area ? areaTone(area.color) : undefined}>
      <span>
        <span className="legend-own" /> Öz işlərin
      </span>
      <span>
        <span className="legend-plan" /> Planlardan (sahələr)
      </span>
    </div>
  );
}
