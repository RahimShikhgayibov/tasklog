export type TodayViewMode = "list" | "plan";

const KEY = "tasklog.todayView";

/** How "Bu gün" was last shown on this device. Storage may be switched off: then always the plan. */
export function readTodayView(): TodayViewMode {
  try {
    return localStorage.getItem(KEY) === "list" ? "list" : "plan";
  } catch {
    return "plan";
  }
}

export function saveTodayView(mode: TodayViewMode) {
  try {
    localStorage.setItem(KEY, mode);
  } catch {
    // Not remembered; the switch still works.
  }
}

const HIDDEN_KEY = "tasklog.planEmptyHidden";

/** "Özüm qururam" was pressed on this day (yyyy-MM-dd), in this browser session. */
export function isPlanEmptyHidden(day: string): boolean {
  try {
    return sessionStorage.getItem(HIDDEN_KEY) === day;
  } catch {
    return false;
  }
}

export function hidePlanEmpty(day: string) {
  try {
    sessionStorage.setItem(HIDDEN_KEY, day);
  } catch {
    // Hidden only until the page is loaded again.
  }
}
