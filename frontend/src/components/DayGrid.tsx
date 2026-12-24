import { useEffect, useLayoutEffect, useRef, useState, type CSSProperties, type PointerEvent, type ReactNode } from "react";
import { usePlannerSettings } from "../api/hooks";
import type { Area, Category, Meeting, Task } from "../api/types";
import { formatTime, formatTimeRange } from "../lib/dates";
import { areaTone } from "../lib/areas";
import { blockLook, gridHours, HOUR_PX, isChip, layoutBlocks, layoutChips, minuteOfDay, px, type PlacedBlock } from "../lib/dayGrid";
import type { MeetingBlock as MeetingSlot } from "../lib/meetings";
import { morningText, splitMorning } from "../lib/morning";
import { usePhone } from "../lib/usePhone";
import type { PlanDrag } from "../lib/usePlanDrag";
import { AreaIcon } from "./AreaIcon";
import { CalendarIcon, CheckIcon, ChevronRightIcon, LockIcon } from "./Icons";
import { MeetingInfo } from "./MeetingInfo";
import { PlanChip } from "./PlanChip";

interface Props {
  /** The tasks with a block today. */
  planned: Task[];
  meetings: MeetingSlot[];
  /** The meetings are from the last time Google could be read. */
  meetingsOld: boolean;
  categoryById: Map<string, Category>;
  /** The area of a plan's task. */
  areaOf: (task: Task) => Area | undefined;
  selectedId: string | null;
  onSelect: (id: string) => void;
  /** A chip's own checkbox. */
  onToggle: (task: Task) => void;
  drag: PlanDrag;
  /** Blocks can be dragged (desktop, and the server is up). */
  canDrag: boolean;
  /** Shown in the middle, over the grid. */
  children?: ReactNode;
}

/** Today as hours from top to bottom, with a card for each plan block. The short tasks of courses and routines are chips at the right. */
export function DayGrid({
  planned,
  meetings,
  meetingsOld,
  categoryById,
  areaOf,
  selectedId,
  onSelect,
  onToggle,
  drag,
  canDrag,
  children,
}: Props) {
  const { focusStart, focusEnd } = usePlannerSettings();
  const phone = usePhone();
  // On a phone the early morning is folded once it is over.
  const all: (Task | MeetingSlot)[] = [...planned, ...meetings];
  const { morning, rest } = phone ? splitMorning(all, new Date()) : { morning: [], rest: all };
  const [morningOpen, setMorningOpen] = useState(false);
  const shown = morningOpen ? all : rest;
  const { first, last } = gridHours(shown, drag.movingId !== null);
  const [opened, setOpened] = useState<{ meeting: Meeting; anchor: HTMLElement } | null>(null);
  const isMeeting = (item: Task | MeetingSlot): item is MeetingSlot => "meeting" in item;
  const isTask = (item: Task | MeetingSlot): item is Task => !isMeeting(item);
  const chips = layoutChips(shown.filter(isTask).filter(isChip), first);
  const blocks = layoutBlocks(shown.filter((item) => isMeeting(item) || !isChip(item)), first, chips);
  const categoryOf = (t: Task) => (t.categoryId ? categoryById.get(t.categoryId) : undefined);
  /** A plan's task has its area's colors; until the areas are loaded, the category's: they are the same. */
  const toneOf = (t: Task) => (t.planId ? areaTone(areaOf(t)?.color ?? categoryOf(t)?.color ?? NO_AREA) : undefined);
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
  const toTop = useRef(false); // the morning was opened or closed: that is what to look at
  useLayoutEffect(() => {
    const box = scroller.current!;
    if (toTop.current) {
      toTop.current = false;
      firstBefore.current = first;
      box.scrollTop = 0;
      return;
    }
    // A shorter grid may have pulled scrollTop up already: count from where it was.
    const from = first > firstBefore.current ? scrolledTo.current : box.scrollTop;
    box.scrollTop = from + (firstBefore.current - first) * HOUR_PX;
    firstBefore.current = first;
  }, [first, morningOpen]); // the morning can also open without a new first hour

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
        {morning.length > 0 ? (
          <button
            type="button"
            className="morning-pill"
            aria-expanded={morningOpen}
            onClick={() => {
              toTop.current = true;
              setMorningOpen(!morningOpen);
            }}
          >
            <ChevronRightIcon size={12} />
            {morningOpen ? "Gizlət" : morningText(morning.filter(isTask), morning.filter(isMeeting))}
          </button>
        ) : null}
        <div ref={drag.gridRef} className="day-grid" style={{ height: (last - first) * HOUR_PX }}>
          {Array.from({ length: last - first + 1 }, (_, i) => (
            <div key={i} className="hour" style={{ top: i * HOUR_PX }} aria-hidden="true">
              <span>{String(first + i).padStart(2, "0")}:00</span>
            </div>
          ))}
          <div className="focus-window" style={{ top: y(clock(focusStart)), height: px(clock(focusEnd) - clock(focusStart)) }} />
          <NowLine first={first} last={last} />
          <div className="day-grid-blocks">
            {blocks.map(({ task: item, ...place }) =>
              isMeeting(item) ? (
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
                  category={categoryOf(item)}
                  area={areaOf(item)}
                  tone={toneOf(item)}
                  selected={item.id === selectedId}
                  moving={item.id === drag.movingId}
                  onSelect={() => onSelect(item.id)}
                  onGrab={canDrag && !item.isCompleted ? (e) => drag.grab(e, item) : undefined}
                />
              ),
            )}
            {chips.map(({ task, top }) => (
              <PlanChip
                key={task.id}
                task={task}
                top={top}
                area={areaOf(task)}
                tone={toneOf(task)!}
                selected={task.id === selectedId}
                phone={phone}
                onSelect={() => onSelect(task.id)}
                onToggle={() => onToggle(task)}
              />
            ))}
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

/** For a plan's task whose category and area are both gone. */
const NO_AREA = "#3451d1";

/** --chip-room (styles.css): the chips' strip with its gaps. */
const placeStyle = ({ top, height, column, columns, narrow }: Place): CSSProperties => {
  const gap = column < columns - 1 ? 4 : 0;
  return {
    top,
    height,
    left: narrow ? `calc((100% - var(--chip-room)) * ${column / columns})` : `${(column / columns) * 100}%`,
    width: narrow ? `calc((100% - var(--chip-room)) / ${columns} - ${gap}px)` : `calc(${100 / columns}% - ${gap}px)`,
  };
};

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
  area,
  tone,
  selected,
  moving,
  onSelect,
  onGrab,
}: {
  task: Task;
  place: Place;
  category?: Category;
  /** Of a plan's task, with its colors. */
  area?: Area;
  tone?: CSSProperties;
  selected: boolean;
  /** Being dragged: what stays behind is dimmed. */
  moving: boolean;
  onSelect: () => void;
  onGrab?: (e: PointerEvent<HTMLElement>) => void;
}) {
  const done = task.isCompleted;
  const classes = ["plan-block", done ? "done" : tone ? "area" : blockLook(task, category), place.height < 40 ? "short" : "", selected ? "selected" : "", moving ? "moving" : ""];

  return (
    <button
      type="button"
      className={classes.filter(Boolean).join(" ")}
      style={{ ...tone, ...placeStyle(place) }}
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
        {area ? <AreaIcon icon={area.icon} size={12} /> : null}
        {task.title}
      </span>
      <span className="plan-block-time">{formatTimeRange(task.plannedStart!, task.plannedEnd!)}</span>
    </button>
  );
}
