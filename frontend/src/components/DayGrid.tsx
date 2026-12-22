import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import { usePlannerSettings } from "../api/hooks";
import type { Category, Task } from "../api/types";
import { formatTime, formatTimeRange } from "../lib/dates";
import { blockLook, gridHours, HOUR_PX, layoutBlocks, minuteOfDay, px, type PlacedBlock } from "../lib/dayGrid";
import { CheckIcon, LockIcon } from "./Icons";

interface Props {
  /** The tasks with a block today. */
  planned: Task[];
  categoryById: Map<string, Category>;
  selectedId: string | null;
  onSelect: (id: string) => void;
  /** Shown in the middle, over the grid. */
  children?: ReactNode;
}

/** Today as hours from top to bottom, with a card for each plan block. */
export function DayGrid({ planned, categoryById, selectedId, onSelect, children }: Props) {
  const { focusStart, focusEnd } = usePlannerSettings();
  const { first, last } = gridHours(planned);
  const y = (minutes: number) => px(minutes - first * 60);
  const clock = (hhmm: string) => {
    const [h = 0, m = 0] = hhmm.split(":").map(Number);
    return Math.min(Math.max(h * 60 + m, first * 60), last * 60);
  };

  // On opening: one hour before now is at the top.
  const scroller = useRef<HTMLDivElement>(null);
  const openAt = useRef(y(minuteOfDay(new Date()) - 60));
  useLayoutEffect(() => {
    scroller.current!.scrollTop = openAt.current;
  }, []);

  return (
    <div className="day-grid-box">
      <div ref={scroller} className="day-grid-scroll" tabIndex={0} role="region" aria-label="Günün planı">
        <div className="day-grid" style={{ height: (last - first) * HOUR_PX }}>
          {Array.from({ length: last - first + 1 }, (_, i) => (
            <div key={i} className="hour" style={{ top: i * HOUR_PX }} aria-hidden="true">
              <span>{String(first + i).padStart(2, "0")}:00</span>
            </div>
          ))}
          <div className="focus-window" style={{ top: y(clock(focusStart)), height: px(clock(focusEnd) - clock(focusStart)) }} />
          <NowLine first={first} last={last} />
          <div className="day-grid-blocks">
            {layoutBlocks(planned, first).map((b) => (
              <PlanBlock
                key={b.task.id}
                block={b}
                category={b.task.categoryId ? categoryById.get(b.task.categoryId) : undefined}
                selected={b.task.id === selectedId}
                onSelect={() => onSelect(b.task.id)}
              />
            ))}
          </div>
        </div>
      </div>
      {children}
    </div>
  );
}

/** Passes behind the blocks. Its own component, so only the line is redrawn every minute. */
function NowLine({ first, last }: { first: number; last: number }) {
  const [now, setNow] = useState(() => new Date());

  useEffect(() => {
    // At each full minute, like a clock (a sleeping tab catches up on its next tick).
    let timer: number;
    const tick = () => {
      setNow(new Date());
      timer = window.setTimeout(tick, 60_000 - (Date.now() % 60_000));
    };
    timer = window.setTimeout(tick, 60_000 - (Date.now() % 60_000));
    return () => window.clearTimeout(timer);
  }, []);

  const minutes = minuteOfDay(now);
  if (minutes < first * 60 || minutes > last * 60) return null;
  return (
    <div className="now-line" style={{ top: px(minutes - first * 60) }}>
      <span className="now-time">{formatTime(now)}</span>
    </div>
  );
}

function PlanBlock({
  block: { task, top, height, column, columns },
  category,
  selected,
  onSelect,
}: {
  block: PlacedBlock;
  category?: Category;
  selected: boolean;
  onSelect: () => void;
}) {
  const done = task.isCompleted;
  const classes = ["plan-block", done ? "done" : blockLook(task, category), height < 40 ? "short" : "", selected ? "selected" : ""];

  return (
    <button
      type="button"
      className={classes.filter(Boolean).join(" ")}
      style={{ top, height, left: `${(column / columns) * 100}%`, width: `calc(${100 / columns}% - ${column < columns - 1 ? 4 : 0}px)` }}
      aria-pressed={selected}
      onClick={onSelect}
    >
      {/* As many lines of the title as fit above the time. */}
      <span className="plan-block-title" style={{ WebkitLineClamp: Math.max(1, Math.floor((height - 24) / 15)) }}>
        {done ? (
          <>
            <CheckIcon size={12} />
            <span className="sr-only">Tamamlanıb: </span>
          </>
        ) : task.isPlanLocked ? (
          <>
            <LockIcon size={12} />
            <span className="sr-only">Kilidli: </span>
          </>
        ) : null}
        {task.title}
      </span>
      <span className="plan-block-time">{formatTimeRange(task.plannedStart!, task.plannedEnd!)}</span>
    </button>
  );
}
