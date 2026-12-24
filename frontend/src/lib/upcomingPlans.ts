import type { UpcomingPlan } from "../api/types";

// "Planlardan" on "Gələcək": what the plans will bring.

const KEY = "tasklog.upcomingPlansOpen";

/** Closed until it is opened on this device. Storage may be switched off: then always closed at first. */
export function readUpcomingOpen(): boolean {
  try {
    return localStorage.getItem(KEY) === "1";
  } catch {
    return false;
  }
}

export function saveUpcomingOpen(open: boolean) {
  try {
    localStorage.setItem(KEY, open ? "1" : "0");
  } catch {
    // Not remembered; it still opens and closes.
  }
}

/** The days in their order, each with its rows: the server has sorted them. */
export function byDay(list: UpcomingPlan[]): [day: string, rows: UpcomingPlan[]][] {
  const days = new Map<string, UpcomingPlan[]>();
  for (const u of list) days.set(u.date, [...(days.get(u.date) ?? []), u]);
  return [...days];
}
