import { addDays, differenceInCalendarDays, differenceInMinutes, endOfDay, isSameDay, set, startOfDay } from "date-fns";
import type { Task } from "../api/types";
import { formatDue, formatMinutes, formatTime, isEndOfDay, todayPlanRange } from "./dates";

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

/** The heading of the OverdueBar: "2 iş dünəndən qalıb". */
export function overdueCount(overdue: Task[], now = new Date()): string {
  const allYesterday = overdue.every((t) => differenceInCalendarDays(now, new Date(t.dueAt!)) === 1);
  return `${overdue.length} iş ${allYesterday ? "dünəndən" : "əvvəlki günlərdən"} qalıb`;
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

/** "11 iş · 5 saat 30 dəq planlı · 2 tamamlandı". Overdue tasks are not in the first number. */
export function todaySummary({ planned, unplanned, done }: TodayGroups, now = new Date()): string {
  const count = planned.filter((t) => !isFromEarlierDay(t, now)).length + unplanned.length + done.length;
  const minutes = planned.reduce(
    (sum, t) => sum + differenceInMinutes(new Date(t.plannedEnd!), new Date(t.plannedStart!)),
    0,
  );
  return [`${count} iş`, minutes > 0 ? `${formatMinutes(minutes)} planlı` : null, `${done.length} tamamlandı`]
    .filter(Boolean)
    .join(" · ");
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
