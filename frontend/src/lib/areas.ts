import { isSameDay } from "date-fns";
import type { CSSProperties } from "react";
import type { Area, Category, Task, TaskCounts } from "../api/types";
import { isEndOfDay, todayPlanRange } from "./dates";
import { groupToday, isFromEarlierDay, ofThem } from "./today";

/** The categories whose colors have tokens of their own, light and dark. */
const TONES: Record<string, string> = { "#db2777": "health", "#4d7c0f": "sport", "#c2410c": "study" };

/** The four colors of an area, all from its category's color: --a, --a-soft, --a-ink, --a-tint. */
export function areaTone(color: string): CSSProperties {
  const name = TONES[color.toLowerCase()];
  const tone = name
    ? {
        "--a": `var(--area-${name})`,
        "--a-soft": `var(--area-${name}-soft)`,
        "--a-ink": `var(--area-${name}-ink)`,
        "--a-tint": `var(--area-${name}-tint)`,
      }
    : {
        "--a": color,
        "--a-soft": `color-mix(in srgb, ${color} 14%, var(--surface))`,
        "--a-ink": `color-mix(in srgb, ${color} 70%, var(--ink))`,
        "--a-tint": `color-mix(in srgb, ${color} 40%, var(--surface))`,
      };
  return tone as CSSProperties;
}

/** The categories that are not areas. */
export const plainCategories = (categories: Category[], areas: Area[]) =>
  categories.filter((c) => !areas.some((a) => a.categoryId === c.id));

export interface DoneOfTotal {
  done: number;
  total: number;
}

/** Today in one area; 0/0 when the server names no task of it. */
export const areaCount = (area: Area, counts: TaskCounts | undefined): DoneOfTotal =>
  counts?.todayByCategory?.[area.categoryId] ?? { done: 0, total: 0 };

/** "Bu gün sahələrdə 5 iş var, 1-i edilib."; null when there is nothing today. */
export function areasSummary(counts: DoneOfTotal[]): string | null {
  const total = counts.reduce((sum, c) => sum + c.total, 0);
  const done = counts.reduce((sum, c) => sum + c.done, 0);
  return total === 0 ? null : `Bu gün sahələrdə ${total} iş var, ${done}-${ofThem(done)} edilib.`;
}

/**
 * The "Bu gün" card of an area: first the open tasks from earlier days, then
 * today's by their time. A completed task keeps its place. Counted like the
 * sidebar (GET /api/tasks/counts): overdue open tasks are not in the total.
 */
export function areaToday(tasks: Task[], now = new Date()): DoneOfTotal & { rows: Task[] } {
  const { overdue, planned, unplanned, done } = groupToday(tasks, now);
  const today = [...planned.filter((t) => !isFromEarlierDay(t, now)), ...unplanned, ...done];
  const byTime = (a: Task, b: Task) =>
    // Two without a time: Infinity - Infinity is NaN, so on to the age, which completing does not change.
    timeOfDay(a, now) - timeOfDay(b, now) || a.createdAt.localeCompare(b.createdAt) || a.id.localeCompare(b.id);
  return { rows: [...overdue, ...today.sort(byTime)], done: done.length, total: today.length };
}

/** The start of the plan block, else the deadline's hour; without either, after all others. */
function timeOfDay(t: Task, now: Date): number {
  if (todayPlanRange(t, now)) return Date.parse(t.plannedStart!);
  if (!t.dueAt) return Infinity;
  const due = new Date(t.dueAt);
  // Completed today, due on an earlier day: stays above today's tasks.
  if (due < now && !isSameDay(due, now)) return due.getTime();
  return isSameDay(due, now) && !isEndOfDay(due) ? due.getTime() : Infinity;
}
