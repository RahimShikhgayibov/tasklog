import { useEffect, useState } from "react";
import type { Task } from "../api/types";
import { movable, overdueCount } from "../lib/today";
import { PLAN_TASK_STAYS } from "../lib/plans";
import { usePhone } from "../lib/usePhone";
import { useOffWhileWaking } from "../lib/waking";
import { BottomSheet } from "./BottomSheet";
import { ChevronRightIcon } from "./Icons";

interface Props {
  tasks: Task[];
  /** Moves the deadlines to today (0) or tomorrow (1). */
  onMove: (tasks: Task[], daysFromToday: 0 | 1) => void;
  onOpen: (task: Task) => void;
}

/** "2 iş dünəndən qalıb": the open tasks of earlier days, above the "Bu gün" list. */
export function OverdueBar({ tasks, onMove, onOpen }: Props) {
  const phone = usePhone();
  const [open, setOpen] = useState(false);

  // Closed for good once nothing is left: the next overdue task (say, after
  // midnight) must not bring the sheet up by itself.
  const empty = tasks.length === 0;
  useEffect(() => {
    if (empty) setOpen(false);
  }, [empty]);

  if (empty) return null;
  const count = overdueCount(tasks);
  const all = movable(tasks);

  if (!phone) {
    return (
      <section className="overdue-bar" aria-label="Gecikən işlər">
        <span className="dot" />
        <strong className="nowrap">{count}</strong>
        {/* They are not in the list below, so a name opens the task (to complete or edit it). */}
        <span className="overdue-names">
          {tasks.map((t, i) => (
            <span key={t.id}>
              {i > 0 ? ", " : null}
              <button type="button" title={t.title} onClick={() => onOpen(t)}>
                {t.title}
              </button>
            </span>
          ))}
        </span>
        {all.length > 0 ? <MoveButtons tasks={all} onMove={onMove} /> : null}
      </section>
    );
  }

  return (
    <>
      <button type="button" className="overdue-bar" aria-haspopup="dialog" onClick={() => setOpen(true)}>
        <span className="dot" />
        <strong className="grow">{count}</strong>
        <span className="row muted">
          Bax <ChevronRightIcon size={16} />
        </span>
      </button>
      {open ? (
        <BottomSheet label="Gecikən işlər" onClose={() => setOpen(false)}>
          <h2 className="card-title">{count}</h2>
          <ul className="overdue-list">
            {tasks.map((t) => (
              <li key={t.id}>
                <button
                  type="button"
                  className="overdue-open"
                  onClick={() => {
                    setOpen(false); // the details come up in a sheet of their own
                    onOpen(t);
                  }}
                >
                  <span className="grow">{t.title}</span>
                  <ChevronRightIcon size={16} />
                </button>
                {t.planId ? (
                  <span className="muted small">{PLAN_TASK_STAYS}</span>
                ) : (
                  <span className="row gap-8">
                    <MoveButtons tasks={[t]} onMove={onMove} name={t.title} />
                  </span>
                )}
              </li>
            ))}
          </ul>
          {all.length > 0 ? (
            <>
              <p className="muted small">Hamısı:</p>
              <div className="row gap-8 overdue-all">
                <MoveButtons tasks={all} onMove={onMove} />
              </div>
            </>
          ) : null}
        </BottomSheet>
      ) : null}
    </>
  );
}

function MoveButtons({ tasks, onMove, name }: { tasks: Task[]; onMove: Props["onMove"]; name?: string }) {
  const off = useOffWhileWaking();
  // For screen readers: which task, or that it is all of them.
  const label = (text: string) => `${text}: ${name ?? "bütün gecikənlər"}`;
  return (
    <>
      <button type="button" className="btn btn-outline btn-sm" {...off} aria-label={label("Bu günə al")} onClick={() => onMove(tasks, 0)}>
        Bu günə al
      </button>
      <button type="button" className="btn btn-outline btn-sm" {...off} aria-label={label("Sabaha")} onClick={() => onMove(tasks, 1)}>
        Sabaha
      </button>
    </>
  );
}
