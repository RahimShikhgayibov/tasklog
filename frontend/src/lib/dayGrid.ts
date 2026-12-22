import { differenceInMinutes } from "date-fns";
import type { Category, Task } from "../api/types";

// The geometry of the "Plan" view, as pure functions. Times are the browser's local time.

export const HOUR_PX = 80;
/** A shorter block is drawn as one of this length, so its title can be read. */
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

/** The hours shown: 9–20, extended to whole hours when a block lies outside. */
export function gridHours(planned: Timed[]): { first: number; last: number } {
  const spans = planned.map(span);
  return {
    first: Math.min(9, ...spans.map((s) => Math.floor(s.start / 60))),
    last: Math.max(20, ...spans.map((s) => Math.ceil(s.end / 60))),
  };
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
}

/** Where each block goes, in order of start. `firstHour` is the top of the grid. */
export function layoutBlocks<T extends Timed>(planned: T[], firstHour: number): PlacedBlock<T>[] {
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

    const block = { task, top: px(start - firstHour * 60), height: px(end - start), column, columns: 0 };
    placed.push(block);
    group.push(block);
    for (const b of group) b.columns = columnEnds.length;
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
