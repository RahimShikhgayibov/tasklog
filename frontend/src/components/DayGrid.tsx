import { useEffect, useLayoutEffect, useRef, useState, type PointerEvent, type ReactNode } from "react";
import { usePlannerSettings } from "../api/hooks";
import type { Category, Meeting, Task } from "../api/types";
import { formatTime, formatTimeRange } from "../lib/dates";
import { blockLook, gridHours, HOUR_PX, layoutBlocks, minuteOfDay, px, type PlacedBlock } from "../lib/dayGrid";
import type { MeetingBlock as MeetingSlot } from "../lib/meetings";
import type { PlanDrag } from "../lib/usePlanDrag";
import { CalendarIcon, CheckIcon, LockIcon } from "./Icons";
import { MeetingInfo } from "./MeetingInfo";

interface Props {
  /** The tasks with a block today. */
  planned: Task[];
  meetings: MeetingSlot[];
  /** The meetings are from the last time Google could be read. */
  meetingsOld: boolean;
  categoryById: Map<string, Category>;
  selectedId: string | null;
  onSelect: (id: string) => void;
  drag: PlanDrag;
  /** Blocks can be dragged (desktop, and the server is up). */
  canDrag: boolean;
  /** Shown in the middle, over the grid. */
  children?: ReactNode;
}

/** Today as hours from top to bottom, with a card for each plan block. */
export function DayGrid({
  planned,
  meetings,
  meetingsOld,
  categoryById,
  selectedId,
  onSelect,
  drag,
  canDrag,
  children,
}: Props) {
  const { focusStart, focusEnd } = usePlannerSettings();
  const { first, last } = gridHours([...planned, ...meetings], drag.movingId !== null);
  const [opened, setOpened] = useState<{ meeting: Meeting; anchor: HTMLElement } | null>(null);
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

  // Hours added or taken away at the top: what is on screen stays where it is.
  const firstBefore = useRef(first);
  const scrolledTo = useRef(0);
  useLayoutEffect(() => {
    const box = scroller.current!;
    // A shorter grid may have pulled scrollTop up already: count from where it was.
    const from = first > firstBefore.current ? scrolledTo.current : box.scrollTop;
    box.scrollTop = from + (firstBefore.current - first) * HOUR_PX;
    firstBefore.current = first;
  }, [first]);

  return (
    <div className="day-grid-box">
      <div
        ref={scroller}
        className="day-grid-scroll"
        tabIndex={0}
        role="region"
        aria-label="Günün planı"
        onScroll={(e) => (scrolledTo.current = e.currentTarget.scrollTop)}
      >
        <div ref={drag.gridRef} className="day-grid" style={{ height: (last - first) * HOUR_PX }}>
          {Array.from({ length: last - first + 1 }, (_, i) => (
            <div key={i} className="hour" style={{ top: i * HOUR_PX }} aria-hidden="true">
              <span>{String(first + i).padStart(2, "0")}:00</span>
            </div>
          ))}
          <div className="focus-window" style={{ top: y(clock(focusStart)), height: px(clock(focusEnd) - clock(focusStart)) }} />
          <NowLine first={first} last={last} />
          <div className="day-grid-blocks">
            {layoutBlocks<Task | MeetingSlot>([...planned, ...meetings], first).map(({ task: item, ...place }) =>
              "meeting" in item ? (
                <MeetingBlock
                  key={item.id}
                  meeting={item.meeting}
                  place={place}
                  old={meetingsOld}
                  open={opened?.meeting === item.meeting}
                  onOpen={(anchor) => setOpened({ meeting: item.meeting, anchor })}
                />
              ) : (
                <PlanBlock
                  key={item.id}
                  task={item}
                  place={place}
                  category={item.categoryId ? categoryById.get(item.categoryId) : undefined}
                  selected={item.id === selectedId}
                  moving={item.id === drag.movingId}
                  onSelect={() => onSelect(item.id)}
                  onGrab={canDrag && !item.isCompleted ? (e) => drag.grab(e, item) : undefined}
                />
              ),
            )}
            {drag.target ? (
              <div
                className={drag.target.overMeeting ? "drop-target warn" : "drop-target"}
                style={{ top: y(drag.target.start), height: px(drag.target.end - drag.target.start) }}
              />
            ) : null}
          </div>
        </div>
      </div>
      {children}
      {opened ? <MeetingInfo {...opened} onClose={() => setOpened(null)} /> : null}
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

type Place = Omit<PlacedBlock, "task">;

const placeStyle = ({ top, height, column, columns }: Place) => ({
  top,
  height,
  left: `${(column / columns) * 100}%`,
  width: `calc(${100 / columns}% - ${column < columns - 1 ? 4 : 0}px)`,
});

/** As many lines of the title as fit above the time. */
const titleLines = (height: number) => ({ WebkitLineClamp: Math.max(1, Math.floor((height - 24) / 15)) });

function MeetingBlock({
  meeting,
  place,
  old,
  open,
  onOpen,
}: {
  meeting: Meeting;
  place: Place;
  old: boolean;
  open: boolean;
  onOpen: (anchor: HTMLElement) => void;
}) {
  return (
    <button
      type="button"
      className={`plan-block meeting${place.height < 40 ? " short" : ""}${old ? " old" : ""}`}
      style={placeStyle(place)}
      aria-haspopup="dialog"
      aria-expanded={open}
      onClick={(e) => onOpen(e.currentTarget)}
    >
      <span className="plan-block-title" style={titleLines(place.height)}>
        <CalendarIcon size={12} />
        <span className="sr-only">Görüş: </span>
        {meeting.title}
      </span>
      <span className="plan-block-time">{formatTimeRange(meeting.start, meeting.end)}</span>
    </button>
  );
}

function PlanBlock({
  task,
  place,
  category,
  selected,
  moving,
  onSelect,
  onGrab,
}: {
  task: Task;
  place: Place;
  category?: Category;
  selected: boolean;
  /** Being dragged: what stays behind is dimmed. */
  moving: boolean;
  onSelect: () => void;
  onGrab?: (e: PointerEvent<HTMLElement>) => void;
}) {
  const done = task.isCompleted;
  const classes = ["plan-block", done ? "done" : blockLook(task, category), place.height < 40 ? "short" : "", selected ? "selected" : "", moving ? "moving" : ""];

  return (
    <button
      type="button"
      className={classes.filter(Boolean).join(" ")}
      style={placeStyle(place)}
      aria-pressed={selected}
      onPointerDown={onGrab}
      onClick={onSelect}
    >
      <span className="plan-block-title" style={titleLines(place.height)}>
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
