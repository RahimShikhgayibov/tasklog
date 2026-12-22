import type { QueryClient } from "@tanstack/react-query";
import type { TaskQuery } from "../api/client";
import { keys } from "../api/hooks";
import type { Area, CalendarEvents, Category, PlannerSettings, Task } from "../api/types";
import { todayRange, toDateKey } from "./dates";
import { saveMeetings } from "./meetings";

// The last loaded "Bu gün", kept on this device: shown at once while the free
// server wakes up. Logging out deletes it.

const KEY = "tasklog.todayCache";

export interface TodayData {
  /** Every open task due by tonight, the overdue ones included. */
  open: Task[];
  /** Completed today. */
  done: Task[];
  categories?: Category[];
  areas?: Area[];
  settings?: PlannerSettings;
  /** As the server answered; null = no Google Calendar there. */
  calendar?: CalendarEvents | null;
}

export interface TodayCache {
  /** When the tasks were loaded, ISO. */
  savedAt: string;
  /** yyyy-MM-dd */
  day: string;
  data: TodayData;
}

/** The two lists "Bu gün" is made of. */
export function todayQueries(now: Date): { open: TaskQuery; done: TaskQuery } {
  const { start, end } = todayRange(now);
  return {
    open: { status: "open", dueBefore: end.toISOString() },
    done: { status: "completed", completedAfter: start.toISOString() },
  };
}

/** Null when nothing is kept, it cannot be read, or it is of another day. */
export function readTodayCache(day: string): TodayCache | null {
  try {
    const cache = JSON.parse(localStorage.getItem(KEY) ?? "null") as TodayCache | null;
    const usable =
      cache?.day === day &&
      !Number.isNaN(Date.parse(cache.savedAt)) &&
      Array.isArray(cache.data?.open) &&
      Array.isArray(cache.data.done);
    return usable ? cache : null;
  } catch {
    return null;
  }
}

export function saveTodayCache(cache: TodayCache) {
  try {
    localStorage.setItem(KEY, JSON.stringify(cache));
  } catch {
    // No room or no storage: the next start just waits for the server.
  }
}

export function clearTodayCache() {
  try {
    localStorage.removeItem(KEY);
  } catch {
    // Storage is switched off: nothing was kept.
  }
}

/** What is loaded of today; null until both task lists are. */
export function collectToday(qc: QueryClient, now: Date): TodayCache | null {
  const day = toDateKey(now);
  const queries = todayQueries(now);
  const openKey = keys.taskList(queries.open);
  const open = qc.getQueryData<Task[]>(openKey);
  const done = qc.getQueryData<Task[]>(keys.taskList(queries.done));
  if (!open || !done) return null;
  return {
    savedAt: new Date(qc.getQueryState(openKey)!.dataUpdatedAt).toISOString(),
    day,
    data: {
      open,
      done,
      categories: qc.getQueryData(keys.categories),
      areas: qc.getQueryData(keys.areas),
      settings: qc.getQueryData(keys.plannerSettings),
      calendar: qc.getQueryData(keys.calendarEvents(day)),
    },
  };
}

/**
 * Keeps this device's copies up to date: after every answer that belongs to
 * "Bu gün", not after an optimistic change. Returns how to stop.
 */
export function keepToday(qc: QueryClient, clock = () => new Date()): () => void {
  return qc.getQueryCache().subscribe((event) => {
    if (event.type !== "updated" || event.action.type !== "success" || event.action.manual) return;
    const { queryKey, state } = event.query;
    const now = clock();
    const day = toDateKey(now);

    const isMeetings = queryKey[0] === "calendar" && queryKey[2] === day;
    if (isMeetings) {
      const answer = state.data as CalendarEvents | null;
      if (answer && !answer.error) {
        saveMeetings(day, { savedAt: new Date(state.dataUpdatedAt).toISOString(), events: answer.events });
      }
    }

    const isList = queryKey[0] === keys.tasks[0] && queryKey[1] === "list";
    const others: unknown[] = [keys.categories[0], keys.areas[0], keys.plannerSettings[0]];
    if (!isMeetings && !isList && !others.includes(queryKey[0])) return;
    const cache = collectToday(qc, now);
    if (cache) saveTodayCache(cache);
  });
}

/** Puts the kept data where the pages look for it, marked as old: it loads again as soon as it can. */
export function showCached(qc: QueryClient, { savedAt, day, data }: TodayCache) {
  const at = { updatedAt: Date.parse(savedAt) };
  const queries = todayQueries(new Date(`${day}T12:00`));
  qc.setQueryData(keys.taskList(queries.open), data.open, at);
  qc.setQueryData(keys.taskList(queries.done), data.done, at);
  for (const t of [...data.open, ...data.done]) qc.setQueryData(keys.task(t.id), t, at);
  if (data.categories) qc.setQueryData(keys.categories, data.categories, at);
  if (data.areas) qc.setQueryData(keys.areas, data.areas, at);
  if (data.settings) qc.setQueryData(keys.plannerSettings, data.settings, at);
  if (data.calendar !== undefined) qc.setQueryData(keys.calendarEvents(day), data.calendar, at);
  void qc.invalidateQueries({ predicate: (q) => q.queryKey[0] !== keys.auth[0], refetchType: "none" });
}
