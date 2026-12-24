import type { Task } from "../api/types";
import { gridHours, span, type Timed } from "./dayGrid";
import { ofThem } from "./today";

// The phone's plan after 09:00: what was over by then is one line, until it is tapped.

const MORNING_END = 9;

/** From 09:00 on, what ended by 09:00 is the morning. Something still going on at 09:00 stays in the grid. */
export function splitMorning<T extends Timed>(items: T[], now: Date): { morning: T[]; rest: T[] } {
  const isOver = (t: T) => now.getHours() >= MORNING_END && span(t).end <= MORNING_END * 60;
  return { morning: items.filter(isOver), rest: items.filter((t) => !isOver(t)) };
}

/** "07:00–09:00 · 3 iş, 1-i edildi", or "… · 3-ü edildi" when all are; the meetings, if any, after them. */
export function morningText(tasks: Task[], meetings: Timed[]): string {
  const { first } = gridHours([...tasks, ...meetings]);
  const done = tasks.filter((t) => t.isCompleted).length;
  const doneText = `${done}-${ofThem(done)} edildi`;
  return [
    `${String(first).padStart(2, "0")}:00–09:00`,
    tasks.length === 0 ? null : done === tasks.length ? doneText : `${tasks.length} iş, ${doneText}`,
    meetings.length > 0 ? `${meetings.length} görüş` : null,
  ]
    .filter(Boolean)
    .join(" · ");
}
