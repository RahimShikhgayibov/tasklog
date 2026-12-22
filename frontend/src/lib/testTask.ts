import type { Task } from "../api/types";

/** Local time on Tuesday 22 December 2026, as the API sends it. For tests only. */
export const at = (h: number, m = 0, day = 22) => new Date(2026, 11, day, h, m).toISOString();

/** A task due today with sensible defaults. For tests only. */
export const testTask = (id: string, over: Partial<Task> = {}): Task => ({
  id,
  title: id,
  description: null,
  priority: "Medium",
  dueAt: at(23, 59),
  isCompleted: false,
  completedAt: null,
  categoryId: null,
  tags: [],
  recurrence: "None",
  seriesId: id,
  kind: "Quick",
  estimateMinutes: null,
  plannedStart: null,
  plannedEnd: null,
  isPlanLocked: false,
  subTasks: [],
  createdAt: at(9, 0, 20),
  updatedAt: at(9, 0, 20),
  ...over,
});

/** An in-memory localStorage / sessionStorage. For tests only. */
export function fakeStorage(initial: Record<string, string> = {}) {
  const data = new Map(Object.entries(initial));
  return {
    get length() {
      return data.size;
    },
    key: (i: number) => [...data.keys()][i] ?? null,
    getItem: (k: string) => data.get(k) ?? null,
    setItem: (k: string, v: string) => void data.set(k, v),
    removeItem: (k: string) => void data.delete(k),
  };
}

const fail = () => {
  throw new Error("SecurityError");
};

/** Storage that is switched off or full: everything throws. For tests only. */
export const brokenStorage = { length: 1, key: fail, getItem: fail, setItem: fail, removeItem: fail };
