import { addDays, differenceInCalendarDays, differenceInMinutes, endOfDay, isSameDay, set, startOfDay } from "date-fns";
import type { PlannerSettings, Task } from "../api/types";
import { formatDue, formatMinutes, formatTime, isEndOfDay, todayPlanRange } from "./dates";
import { plannedMinutes } from "./labels";

// The rules of the "Bu gün" screen, as pure functions. Days are the
// browser's local days, like everywhere in the app.

/** Open, and the deadline was before today. (A deadline earlier today is still today's work.) */
export function isFromEarlierDay(t: Task, now = new Date()): boolean {
  return !t.isCompleted && !!t.dueAt && new Date(t.dueAt) < startOfDay(now);
}

/** "dünəndən", or "3 gündür" for an older deadline; null when the task is not overdue. */
export function lateLabel(t: Task, now = new Date()): string | null {
  if (!isFromEarlierDay(t, now)) return null;
  const days = differenceInCalendarDays(now, new Date(t.dueAt!));
  return days === 1 ? "dünəndən" : `${days} gündür`;
}

/** "dünəndən", or "əvvəlki günlərdən" when one of them is older. */
const sinceWhen = (overdue: Task[], now: Date) =>
  overdue.every((t) => differenceInCalendarDays(now, new Date(t.dueAt!)) === 1) ? "dünəndən" : "əvvəlki günlərdən";

/**
 * The tasks "Bu günə al" and "Sabaha" may move. A course's or a routine's task
 * stays on its day (the server refuses too): its plan's "Buraxılanda" decides.
 */
export const movable = (tasks: Task[]): Task[] => tasks.filter((t) => !t.planId);

/** The heading of the OverdueBar: "2 iş dünəndən qalıb". */
export function overdueCount(overdue: Task[], now = new Date()): string {
  return `${overdue.length} iş ${sinceWhen(overdue, now)} qalıb`;
}

/** The heading over the leftover tasks beside the plan: "Dünəndən qalanlar". */
export function leftoverTitle(leftover: Task[], now = new Date()): string {
  const since = sinceWhen(leftover, now);
  return `${since.charAt(0).toLocaleUpperCase("az")}${since.slice(1)} qalanlar`;
}

/** "5 iş plansızdır · 2-si dünəndən": the phone's line above the plan. */
export function unplannedLine(leftover: Task[], unplanned: Task[], now = new Date()): string {
  const n = leftover.length;
  const all = `${n + unplanned.length} iş plansızdır`;
  return n === 0 ? all : `${all} · ${n}-${ofThem(n)} ${sinceWhen(leftover, now)}`;
}

/** The ending of "N of them", by how the number is read: 0-ı, 2-si, 3-ü, 6-sı, 10-u, 40-ı. */
export function ofThem(n: number): string {
  if (n === 0) return "ı";
  const ones = ["", "i", "si", "ü", "ü", "i", "sı", "si", "i", "u"][n % 10];
  const tens = ["", "u", "si", "u", "ı", "si", "ı", "i", "i", "ı"][Math.floor(n / 10) % 10];
  return ones || tens || "ü"; // 100-ü
}

const hasBlockToday = (t: Task, now: Date) => todayPlanRange(t, now) !== null;

export interface TodayGroups {
  /** For the OverdueBar. One with a block today is in `planned` too. */
  overdue: Task[];
  /** Open tasks with a block today, by its start. */
  planned: Task[];
  /** Today's open tasks without a block, in the given order. */
  unplanned: Task[];
  done: Task[];
}

/**
 * Sorts today's tasks into groups by each task's own state, not by the list it
 * came from: a row ticked or moved a moment ago is already changed in the
 * cache, while the server lists are refreshed only afterwards.
 */
export function groupToday(tasks: Task[], now = new Date()): TodayGroups {
  const end = endOfDay(now);
  const unique = tasks.filter((t, i) => tasks.findIndex((x) => x.id === t.id) === i);
  // Without a deadline, or moved to a later day just now: no longer today's.
  const open = unique.filter((t) => !t.isCompleted && !!t.dueAt && new Date(t.dueAt) <= end);

  return {
    overdue: open.filter((t) => isFromEarlierDay(t, now)),
    planned: open
      .filter((t) => hasBlockToday(t, now))
      .sort((a, b) => Date.parse(a.plannedStart!) - Date.parse(b.plannedStart!)),
    unplanned: open.filter((t) => !hasBlockToday(t, now) && !isFromEarlierDay(t, now)),
    done: unique.filter((t) => t.isCompleted),
  };
}

/** The day's own tasks, done ones too. Without what is left of earlier days. */
export const ofToday = ({ planned, unplanned, done }: TodayGroups, now = new Date()): Task[] => [
  ...planned.filter((t) => !isFromEarlierDay(t, now)),
  ...unplanned,
  ...done,
];

/**
 * "11 iş · 5 saat 30 dəq planlı · 2 tamamlandı", or with tasks of courses and
 * routines "20 iş · 9-u planlardan · 5 tamamlandı". Overdue tasks are not in the first number.
 */
export function todaySummary(groups: TodayGroups, now = new Date()): string {
  const { planned, done } = groups;
  const tasks = ofToday(groups, now);
  const count = tasks.length;
  const fromPlans = tasks.filter((t) => t.planId).length;
  if (fromPlans > 0) return `${count} iş · ${fromPlans}-${ofThem(fromPlans)} planlardan · ${done.length} tamamlandı`;
  const minutes = planned.reduce(
    (sum, t) => sum + differenceInMinutes(new Date(t.plannedEnd!), new Date(t.plannedStart!)),
    0,
  );
  return [`${count} iş`, minutes > 0 ? `${formatMinutes(minutes)} planlı` : null, `${done.length} tamamlandı`]
    .filter(Boolean)
    .join(" · ");
}

/**
 * The empty plan's line: "11 iş, təxminən 5 saat 30 dəq". Counts what the
 * planner may place: today's open Dərin and Vacib tasks, overdue included.
 * null when there are none.
 */
export function emptyPlanSummary({ overdue, unplanned }: TodayGroups, settings: PlannerSettings): string | null {
  const tasks = [...overdue, ...unplanned].filter((t) => t.kind !== "Normal");
  if (tasks.length === 0) return null;
  const minutes = tasks.reduce((sum, t) => sum + plannedMinutes(t, settings), 0);
  return `${tasks.length} iş, təxminən ${formatMinutes(minutes)}`;
}

/**
 * The deadline moved to today (0) or tomorrow (1): the same time of day. One
 * without a time is stored as 23:59 local, so it stays "without a time".
 */
export function moveDue(dueIso: string, daysFromToday: 0 | 1, now = new Date()): string {
  const old = new Date(dueIso);
  return set(addDays(startOfDay(now), daysFromToday), {
    hours: old.getHours(),
    minutes: old.getMinutes(),
    seconds: old.getSeconds(),
  }).toISOString();
}

/**
 * The deadline of a task put into today's plan, as the server sets it: one from
 * an earlier day moves to today, none becomes today without a time.
 */
export function dueInTodaysPlan(dueIso: string | null, now = new Date()): string {
  if (!dueIso) return set(startOfDay(now), { hours: 23, minutes: 59 }).toISOString();
  return new Date(dueIso) < startOfDay(now) ? moveDue(dueIso, 0, now) : dueIso;
}

/**
 * The time at the end of a task row.
 * On "Bu gün": the plan block, else the hour of the deadline, else nothing
 * (the day itself is not written). On other screens: the deadline with its day.
 * A completed task shows when it was completed.
 */
export function rowTime(t: Task, onToday: boolean, now = new Date()): string {
  if (t.isCompleted) return t.completedAt ? formatTime(new Date(t.completedAt)) : "";
  if (!onToday) return t.dueAt ? formatDue(t.dueAt, now) : "";

  const block = todayPlanRange(t, now);
  if (block) return block;
  if (!t.dueAt) return "";
  const due = new Date(t.dueAt);
  return isSameDay(due, now) && !isEndOfDay(due) ? formatTime(due) : "";
}
