import type { Category, Task } from "../api/types";
import { usePlannerSettings } from "../api/hooks";
import { todayPlanRange } from "../lib/dates";
import { kindLabel, plannedMinutes, recurrenceLabel } from "../lib/labels";
import { lateLabel, rowTime } from "../lib/today";
import { CheckIcon, LockIcon, RepeatIcon, SubtaskIcon } from "./Icons";
import { KindIcon } from "./KindIcon";

interface Props {
  task: Task;
  category?: Category;
  selected: boolean;
  /** The deadline has passed: the date is red. */
  overdue?: boolean;
  /** On "Bu gün" the time column has no day, and shows the plan block. */
  onToday?: boolean;
  onSelect: () => void;
  onToggle: () => void;
}

/**
 * One line on desktop; on a phone the title has its own line and the rest
 * goes under it (same markup, see "task rows" in styles.css).
 */
export function TaskRow({ task, category, selected, overdue, onToday = false, onSelect, onToggle }: Props) {
  const settings = usePlannerSettings();
  const done = task.isCompleted;
  const doneSubs = task.subTasks.filter((s) => s.isDone).length;
  const time = rowTime(task, onToday);
  const lateSince = lateLabel(task);
  const block = onToday && !done && todayPlanRange(task) !== null;
  const late = overdue && !block; // a plan block is not a deadline

  return (
    <div className={`task-row${done ? " done" : ""}${selected ? " selected" : ""}`}>
      <button
        type="button"
        className="check-hit"
        aria-label={done ? "Tamamlanmamış kimi işarələ" : "Tamamlandı kimi işarələ"}
        onClick={onToggle}
      >
        <span className={done ? "check checked" : "check"}>
          {done ? <CheckIcon size={13} strokeWidth={3} /> : null}
        </span>
      </button>
      {/* The whole text area opens the detail panel. */}
      <button type="button" className="task-main" onClick={onSelect} aria-pressed={selected}>
        <span className="task-title">{task.title}</span>
        <span className="task-meta">
          {lateSince ? <span className="pill pill-late">{lateSince}</span> : null}
          {task.priority === "High" ? <span className="pill pill-high">Yüksək</span> : null}
          {task.subTasks.length > 0 ? (
            <span className="meta-item" title="Alt tapşırıqlar">
              <SubtaskIcon size={13} />
              {doneSubs}/{task.subTasks.length}
            </span>
          ) : null}
          {task.recurrence !== "None" ? (
            <span className="meta-item recur" title={recurrenceLabel(task.recurrence)}>
              <RepeatIcon size={13} />
              <span className="sr-only">{recurrenceLabel(task.recurrence)}</span>
            </span>
          ) : null}
          <span className="meta-item meta-kind" title={kindLabel(task.kind)}>
            <KindIcon kind={task.kind} />
            <span className="sr-only">{kindLabel(task.kind)}, </span>
            {plannedMinutes(task, settings)} dəq
          </span>
          <span className="meta-item meta-category" title={category?.name}>
            {category ? (
              <>
                <span className="dot" style={{ background: category.color }} />
                {/* Desktop: the dot only (the name is for screen readers); a phone writes it. */}
                <span className="category-name">{category.name}</span>
              </>
            ) : null}
          </span>
          <span className={late ? "meta-time overdue" : "meta-time"}>
            {block && task.isPlanLocked ? (
              <>
                <LockIcon size={12} />
                <span className="sr-only">kilidli, </span>
              </>
            ) : null}
            {time}
          </span>
        </span>
      </button>
    </div>
  );
}
