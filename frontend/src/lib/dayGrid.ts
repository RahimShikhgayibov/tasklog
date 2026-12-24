import { differenceInMinutes } from "date-fns";
import type { Category, Task } from "../api/types";

// The geometry of the "Plan" view, as pure functions. Times are the browser's local time.

export const HOUR_PX = 80;
/** A shorter block is drawn as one of this length, so its title can be read; a plan's task becomes a chip. */
const MIN_BLOCK_MINUTES = 15;
const DAY_MINUTES = 24 * 60;

/** Anything with a time today: a task's block or a meeting. */
export type Timed = Pick<Task, "plannedStart" | "plannedEnd">;

export const px = (minutes: number) => (minutes * HOUR_PX) / 60;

export const minuteOfDay = (d: Date) => d.getHours() * 60 + d.getMinutes();

/** Minutes from midnight. The end comes from the length, so a block over midnight stops at 24:00. */
export function span(t: Timed): { start: number; end: number } {
  const from = new Date(t.plannedStart!);
  const start = minuteOfDay(from);
  return { start, end: Math.min(start + differenceInMinutes(new Date(t.plannedEnd!), from), DAY_MINUTES) };
}

/** The hours shown: 9–20 (7–23 while something is dragged), extended to whole hours when a block lies outside. */
export function gridHours(planned: Timed[], dragging = false): { first: number; last: number } {
  const spans = planned.map(span);
  return {
    first: Math.min(dragging ? 7 : 9, ...spans.map((s) => Math.floor(s.start / 60))),
    last: Math.max(dragging ? 23 : 20, ...spans.map((s) => Math.ceil(s.end / 60))),
  };
}

/** A course's or a routine's task too short for a block. Without a block at all it is neither: it stays in "Plansız". */
export const isChip = (t: Task): boolean =>
  !!t.planId &&
  !!t.plannedStart &&
  !!t.plannedEnd &&
  differenceInMinutes(new Date(t.plannedEnd), new Date(t.plannedStart)) < MIN_BLOCK_MINUTES;

/** As in styles.css (.plan-chip). */
const CHIP_PX = 24;
/** From one chip to the next, when they would touch. */
const CHIP_STEP_PX = 26;

export interface PlacedChip {
  task: Task;
  /** From the top of the grid, px. */
  top: number;
}

/** The chips in their strip at the right: each at its start, or right under the one it would touch. */
export function layoutChips(chips: Task[], firstHour: number): PlacedChip[] {
  const placed: PlacedChip[] = [];
  // Completing a task must not move its chip, hence not the order of the list.
  const inOrder = [...chips].sort(
    (a, b) => span(a).start - span(b).start || a.createdAt.localeCompare(b.createdAt) || a.id.localeCompare(b.id),
  );
  for (const task of inOrder) {
    const top = px(span(task).start - firstHour * 60);
    const above = placed.at(-1);
    placed.push({ task, top: above && top < above.top + CHIP_PX ? above.top + CHIP_STEP_PX : top });
  }
  return placed;
}

export interface PlacedBlock<T extends Timed = Task> {
  /** What was placed: a task, or a meeting. */
  task: T;
  /** From the top of the grid, px. */
  top: number;
  height: number;
  /** Overlapping blocks share the width: this one's place, out of `columns`. */
  column: number;
  columns: number;
  /** Beside a chip: the columns leave the chips' strip free. */
  narrow: boolean;
}

/**
 * Where each block goes, in order of start. `firstHour` is the top of the grid.
 * A block beside a chip gets narrower, together with those it shares the width
 * with: with one of them at full width, their columns would cover each other.
 */
export function layoutBlocks<T extends Timed>(planned: T[], firstHour: number, chips: PlacedChip[] = []): PlacedBlock<T>[] {
  const items = planned
    .map((task) => {
      const { start, end } = span(task);
      return { task, start, end: Math.max(end, start + MIN_BLOCK_MINUTES) };
    })
    .sort((a, b) => a.start - b.start || b.end - a.end);

  const placed: PlacedBlock<T>[] = [];
  let group: PlacedBlock<T>[] = []; // blocks that overlap, directly or through one another
  let columnEnds: number[] = [];

  for (const { task, start, end } of items) {
    if (columnEnds.every((e) => e <= start)) {
      group = [];
      columnEnds = [];
    }
    const free = columnEnds.findIndex((e) => e <= start);
    const column = free === -1 ? columnEnds.length : free;
    columnEnds[column] = end;

    const top = px(start - firstHour * 60);
    const height = px(end - start);
    const besideChip = chips.some((c) => top < c.top + CHIP_PX && c.top < top + height);
    const block = { task, top, height, column, columns: 0, narrow: besideChip };
    placed.push(block);
    group.push(block);
    const narrow = group.some((b) => b.narrow);
    for (const b of group) Object.assign(b, { columns: columnEnds.length, narrow });
  }

  return placed;
}

export type BlockLook = "focus" | "quick" | "personal" | "plain";

/** The block's colours. "Personal" is an Adi task in the category "Şəxsi". */
export function blockLook(t: Task, category?: Category): BlockLook {
  if (t.kind === "Deep") return "focus";
  if (t.kind === "Quick") return "quick";
  return category?.name.toLocaleLowerCase("az") === "şəxsi" ? "personal" : "plain";
}

// ---------- dragging ----------

/** A block starts and ends on a five-minute step (the server refuses anything else). */
const STEP = 5;
const MAX_BLOCK_MINUTES = 480;

/** How long the dropped block will be: `minutes`, up to a whole step. */
export const blockLength = (minutes: number) => Math.min(Math.max(Math.ceil(minutes / STEP) * STEP, STEP), MAX_BLOCK_MINUTES);

/** The minute of the day for a block whose top edge is `top` px below the grid's, on a step and inside the hours shown. */
export function startAt(top: number, length: number, { first, last }: { first: number; last: number }): number {
  const minute = Math.round((first * 60 + (top * 60) / HOUR_PX) / STEP) * STEP;
  return Math.max(Math.min(minute, last * 60 - length), first * 60);
}

export interface DropTarget {
  /** Minutes from midnight. */
  start: number;
  end: number;
  overMeeting: boolean;
}

export function dropTarget(start: number, length: number, meetings: Timed[]): DropTarget {
  const end = start + length;
  const overMeeting = meetings.map(span).some((m) => m.start < end && start < m.end);
  return { start, end, overMeeting };
}

const clock = (minute: number) =>
  `${String(Math.floor(minute / 60) % 24).padStart(2, "0")}:${String(minute % 60).padStart(2, "0")}`;

/** "10:05–11:35", with a warning over a meeting. */
export const dropLabel = ({ start, end, overMeeting }: DropTarget) =>
  `${clock(start)}–${clock(end)}${overMeeting ? " · Görüşlə üst-üstə düşür" : ""}`;

/** The target as the server wants it: UTC times on `day` (local). */
export function dropTimes({ start, end }: DropTarget, day: Date): { start: string; end: string } {
  const at = (minute: number) => new Date(day.getFullYear(), day.getMonth(), day.getDate(), 0, minute).toISOString();
  return { start: at(start), end: at(end) };
}

/** The task's block from another "HH:mm" of the day on, rounded to a step; as long as it was. */
export function blockAt(t: Timed, time: string, day = new Date()): { start: string; end: string } {
  const [h = 0, m = 0] = time.split(":").map(Number);
  const start = Math.min(Math.round((h * 60 + m) / STEP) * STEP, DAY_MINUTES - STEP);
  const length = blockLength(differenceInMinutes(new Date(t.plannedEnd!), new Date(t.plannedStart!)));
  return dropTimes({ start, end: start + length, overMeeting: false }, day);
}

const EDGE_PX = 48;
const MAX_SCROLL = 700;

/** How fast the grid scrolls by itself (px a second, negative = up) with the pointer at `y`, near the edge of `top`–`bottom`. */
export function edgeScroll(y: number, top: number, bottom: number): number {
  const up = top + EDGE_PX - y;
  const down = y - (bottom - EDGE_PX);
  if (up <= 0 && down <= 0) return 0;
  const speed = (Math.min(Math.max(up, down), EDGE_PX) / EDGE_PX) * MAX_SCROLL;
  return up > down ? -speed : speed;
}
