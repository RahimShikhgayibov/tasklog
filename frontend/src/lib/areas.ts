import { isSameDay } from "date-fns";
import type { CSSProperties } from "react";
import type { Area, Category, Plan, Task, TaskCounts } from "../api/types";
import { formatTime, isEndOfDay, todayPlanRange } from "./dates";
import { groupToday, isFromEarlierDay, ofThem } from "./today";

/** The categories whose colors have tokens of their own, light and dark. */
const TONES: Record<string, string> = { "#db2777": "health", "#4d7c0f": "sport", "#c2410c": "study" };

/**
 * The four colors of an area, all from its category's color: --a, --a-soft, --a-ink, --a-tint.
 * For a color without tokens, styles.css makes --a from --a-base: lighter in dark mode.
 */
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
        "--a-base": color,
        "--a-soft": `color-mix(in srgb, ${color} 14%, var(--surface))`,
        "--a-ink": `color-mix(in srgb, ${color} 70%, var(--ink))`,
        "--a-tint": `color-mix(in srgb, ${color} 40%, var(--surface))`,
      };
  return tone as CSSProperties;
}

/** The area of a plan's task, by its category; by its plan when the category was changed. Undefined for any other task. */
export function planTaskArea(t: Task, areas: Area[], plans: Plan[]): Area | undefined {
  if (!t.planId) return undefined;
  return areas.find((a) => a.categoryId === t.categoryId) ?? areas.find((a) => a.id === plans.find((p) => p.id === t.planId)?.areaId);
}

/** The area with the most of these tasks; of two with as many, the one met first. */
export function mostPlanTasks(tasks: Task[], areaOf: (t: Task) => Area | undefined): Area | undefined {
  const counts = new Map<Area, number>();
  for (const area of tasks.map(areaOf)) if (area) counts.set(area, (counts.get(area) ?? 0) + 1);
  return [...counts].reduce<[Area | undefined, number]>((most, next) => (next[1] > most[1] ? next : most), [undefined, 0])[0];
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

/**
 * "Bu gün planlardan 9 iş gəlib, 2-si edilib." when plans have tasks today, else "Bu gün sahələrdə 5 iş var, …";
 * "… hələ heç biri edilməyib." for none done, null when there is nothing today.
 */
export function areasSummary(counts: DoneOfTotal[], fromPlans: DoneOfTotal = { done: 0, total: 0 }): string | null {
  const doneText = (done: number) => (done === 0 ? "hələ heç biri edilməyib" : `${done}-${ofThem(done)} edilib`);
  if (fromPlans.total > 0) return `Bu gün planlardan ${fromPlans.total} iş gəlib, ${doneText(fromPlans.done)}.`;
  const total = counts.reduce((sum, c) => sum + c.total, 0);
  const done = counts.reduce((sum, c) => sum + c.done, 0);
  if (total === 0) return null;
  return `Bu gün sahələrdə ${total} iş var, ${doneText(done)}.`;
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
    sortKey(a, now) - sortKey(b, now) || a.createdAt.localeCompare(b.createdAt) || a.id.localeCompare(b.id);
  return { rows: [...overdue, ...today.sort(byTime)], done: done.length, total: today.length };
}

/** Today's time of a task: the start of its plan block, else the deadline's hour. Completing does not change it. */
function plannedTime(t: Task, now: Date): Date | null {
  if (todayPlanRange(t, now)) return new Date(t.plannedStart!);
  const due = t.dueAt ? new Date(t.dueAt) : null;
  return due && isSameDay(due, now) && !isEndOfDay(due) ? due : null;
}

/** By the time that is shown; without one, after all others. */
function sortKey(t: Task, now: Date): number {
  const time = plannedTime(t, now);
  if (time) return time.getTime();
  // Completed today, due on an earlier day: stays above today's tasks.
  const due = t.dueAt ? new Date(t.dueAt) : null;
  return due && due < now && !isSameDay(due, now) ? due.getTime() : Infinity;
}

/** The time in an area's row, "14:00" or nothing. Not when it was completed: the rows are in this order. */
export function areaRowTime(t: Task, now = new Date()): string {
  const time = plannedTime(t, now);
  return time ? formatTime(time) : "";
}
