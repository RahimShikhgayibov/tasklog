import { useState, type ReactNode } from "react";
import { usePlaceTask, usePlannerSettings } from "../api/hooks";
import type { Category, Task } from "../api/types";
import { formatDue } from "../lib/dates";
import { kindLabel, plannedMinutes } from "../lib/labels";
import { isFromEarlierDay, leftoverTitle, unplannedLine } from "../lib/today";
import type { PlanDrag } from "../lib/usePlanDrag";
import { useOffWhileWaking } from "../lib/waking";
import { BottomSheet } from "./BottomSheet";
import { ChevronRightIcon, GripIcon } from "./Icons";
import { KindIcon } from "./KindIcon";

interface Props {
  /** Open tasks of earlier days without a block today. */
  leftover: Task[];
  /** Today's open tasks without a block. */
  unplanned: Task[];
  categoryById: Map<string, Category>;
  onOpen: (task: Task) => void;
}

/** Desktop: beside the day grid; a card can be dragged into it. */
export function UnplannedPanel({ leftover, unplanned, categoryById, onOpen, drag }: Props & { drag: PlanDrag }) {
  const off = useOffWhileWaking();
  return (
    <aside className="unplanned-panel" aria-label="Plansız işlər">
      <Groups leftover={leftover} unplanned={unplanned}>
        {(t) => (
          <button
            type="button"
            className={t.id === drag.movingId ? "unplanned-card moving" : "unplanned-card"}
            title={off.title}
            onPointerDown={off.disabled ? undefined : (e) => drag.grab(e, t)}
            onClick={() => onOpen(t)}
          >
            <GripIcon size={16} />
            <TaskText task={t} category={t.categoryId ? categoryById.get(t.categoryId) : undefined} />
          </button>
        )}
      </Groups>
      <p className="drag-hint" title={off.title}>
        Kartı tutub plana sürüşdür
      </p>
    </aside>
  );
}

/** Phone: one line above the grid; the same list comes up in a sheet, with "Plana qoy" on each task. */
export function UnplannedLine({ leftover, unplanned, categoryById, onOpen }: Props) {
  const [open, setOpen] = useState(false);
  const count = leftover.length + unplanned.length;

  return (
    <>
      {count > 0 ? (
        <button type="button" className="unplanned-line" aria-haspopup="dialog" onClick={() => setOpen(true)}>
          <span className="grow">{unplannedLine(leftover, unplanned)}</span>
          <ChevronRightIcon size={16} />
        </button>
      ) : null}
      {open ? (
        <BottomSheet label="Plansız işlər" onClose={() => setOpen(false)}>
          {count === 0 ? <p className="muted">Plansız iş qalmayıb.</p> : null}
          <Groups leftover={leftover} unplanned={unplanned}>
            {(t) => (
              <SheetRow
                task={t}
                category={t.categoryId ? categoryById.get(t.categoryId) : undefined}
                onOpen={() => {
                  setOpen(false); // the details come up in a sheet of their own
                  onOpen(t);
                }}
              />
            )}
          </Groups>
        </BottomSheet>
      ) : null}
    </>
  );
}

function Groups({
  leftover,
  unplanned,
  children,
}: Pick<Props, "leftover" | "unplanned"> & { children: (t: Task) => ReactNode }) {
  const groups = [
    { title: leftoverTitle(leftover), tasks: leftover, late: true },
    { title: "Plansız", tasks: unplanned, late: false },
  ].filter((g) => g.tasks.length > 0);

  return groups.map((g) => (
    <section key={String(g.late)} className="unplanned-group" aria-label={g.title}>
      <h2 className={g.late ? "unplanned-title late" : "unplanned-title"}>
        {g.title} · {g.tasks.length}
      </h2>
      <ul>
        {g.tasks.map((t) => (
          <li key={t.id}>{children(t)}</li>
        ))}
      </ul>
    </section>
  ));
}

function SheetRow({ task, category, onOpen }: { task: Task; category?: Category; onOpen: () => void }) {
  const place = usePlaceTask();
  const off = useOffWhileWaking();
  return (
    <>
      <div className="row gap-8">
        <button type="button" className="unplanned-open" onClick={onOpen}>
          <TaskText task={task} category={category} />
        </button>
        <button
          type="button"
          className="btn btn-outline btn-place"
          aria-label={`Plana qoy: ${task.title}`}
          title={off.title}
          disabled={off.disabled || place.isPending}
          onClick={() => place.mutate(task.id)}
        >
          Plana qoy
        </button>
      </div>
      {place.error ? (
        <p className="form-error" role="alert">
          {place.error.message}
        </p>
      ) : null}
    </>
  );
}

/** The title, and under it the date (from an earlier day) or the kind and length. */
function TaskText({ task, category }: { task: Task; category?: Category }) {
  const settings = usePlannerSettings();
  return (
    <span className="unplanned-text">
      <span className="unplanned-name">{task.title}</span>
      <span className="unplanned-meta">
        {isFromEarlierDay(task) ? (
          <span className="late">{formatDue(task.dueAt!)}</span>
        ) : (
          <span className="meta-item" title={kindLabel(task.kind)}>
            <KindIcon kind={task.kind} size={13} />
            <span className="sr-only">{kindLabel(task.kind)}, </span>
            {plannedMinutes(task, settings)} dəq
          </span>
        )}
        {category ? (
          <span title={category.name}>
            <span className="dot" style={{ background: category.color }} />
            <span className="sr-only">{category.name}</span>
          </span>
        ) : null}
      </span>
    </span>
  );
}
