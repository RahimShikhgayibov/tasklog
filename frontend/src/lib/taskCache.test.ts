import { describe, expect, it } from "vitest";
import type { Task, TaskCounts } from "../api/types";
import {
  buildUpdateInput,
  isNoopPatch,
  toUpdateInput,
  updateCachedTask,
  withCompleted,
  withPatch,
  withSubTaskDone,
} from "./taskCache";

const task = (over: Partial<Task> = {}): Task => ({
  id: "t1",
  title: "Hesabat hazırla",
  description: null,
  priority: "Medium",
  dueAt: null,
  isCompleted: false,
  completedAt: null,
  categoryId: null,
  tags: [],
  recurrence: "None",
  seriesId: "t1",
  kind: "Quick",
  estimateMinutes: null,
  plannedStart: null,
  plannedEnd: null,
  isPlanLocked: false,
  subTasks: [
    { id: "s1", title: "Birinci", isDone: false, order: 0 },
    { id: "s2", title: "İkinci", isDone: false, order: 1 },
  ],
  createdAt: "2026-12-17T09:00:00Z",
  updatedAt: "2026-12-17T09:00:00Z",
  ...over,
});

describe("buildUpdateInput", () => {
  it("keeps an earlier edit when a second field is saved right after", () => {
    // 1) description saved on blur → applied to the cached task (optimistic)
    const afterFirst = withPatch({ description: "Yeni təsvir" })(task());
    // 2) priority changed a moment later: built from the newest copy
    const second = buildUpdateInput(afterFirst, { priority: "High" });

    expect(second.description).toBe("Yeni təsvir");
    expect(second.priority).toBe("High");
  });

  it("would lose the edit if built from the old copy (the bug it fixes)", () => {
    const stale = buildUpdateInput(task(), { priority: "High" });
    expect(stale.description).toBeNull();
  });

  it("sends every editable field", () => {
    expect(Object.keys(buildUpdateInput(task(), {})).sort()).toEqual(
      ["categoryId", "description", "dueAt", "estimateMinutes", "kind", "priority", "recurrence", "tags", "title"].sort(),
    );
  });
});

describe("toUpdateInput", () => {
  it("carries kind and estimate, so saving another field keeps them", () => {
    const deep = task({ kind: "Deep", estimateMinutes: 120 });

    expect(toUpdateInput(deep)).toMatchObject({ kind: "Deep", estimateMinutes: 120 });
    expect(buildUpdateInput(deep, { priority: "High" })).toMatchObject({
      priority: "High",
      kind: "Deep",
      estimateMinutes: 120,
    });
  });

  it("leaves the planner's block out (the server owns it)", () => {
    const planned = task({ plannedStart: "2026-12-17T06:00:00Z", plannedEnd: "2026-12-17T07:30:00Z" });

    expect(toUpdateInput(planned)).not.toHaveProperty("plannedStart");
    expect(toUpdateInput(planned)).not.toHaveProperty("plannedEnd");
  });

  it("a kind change is a real change", () => {
    expect(isNoopPatch(task(), { kind: "Deep" })).toBe(false);
    expect(isNoopPatch(task(), { kind: "Quick" })).toBe(true);
  });
});

describe("isNoopPatch", () => {
  it("is true when nothing changes", () => {
    expect(isNoopPatch(task(), { priority: "Medium" })).toBe(true);
  });

  it("is false when a field changes", () => {
    expect(isNoopPatch(task(), { priority: "High" })).toBe(false);
  });
});

describe("updateCachedTask", () => {
  it("changes the matching task in a list and keeps the others", () => {
    const list = [task(), task({ id: "t2", title: "Başqa" })];
    const next = updateCachedTask(list, "t1", withCompleted(true, "2026-12-17T10:00:00Z")) as Task[];

    expect(next[0]!.isCompleted).toBe(true);
    expect(next[0]!.completedAt).toBe("2026-12-17T10:00:00Z");
    expect(next[1]).toBe(list[1]);
  });

  it("returns the same list when the task is not in it", () => {
    const list = [task({ id: "t2" })];
    expect(updateCachedTask(list, "t1", withPatch({ priority: "High" }))).toBe(list);
  });

  it("changes a single cached task", () => {
    const next = updateCachedTask(task(), "t1", withSubTaskDone("s2", true)) as Task;
    expect(next.subTasks.map((s) => s.isDone)).toEqual([false, true]);
  });

  it("leaves other cached values (e.g. counts) alone", () => {
    const counts: TaskCounts = { today: 1, overdue: 0, upcoming: 2, allOpen: 3, byCategory: {} };
    expect(updateCachedTask(counts, "t1", withPatch({ priority: "High" }))).toBe(counts);
    expect(updateCachedTask(undefined, "t1", withPatch({ priority: "High" }))).toBeUndefined();
  });

  it("reopening clears the completion time", () => {
    const done = task({ isCompleted: true, completedAt: "2026-12-17T10:00:00Z" });
    const next = updateCachedTask(done, "t1", withCompleted(false, "2026-12-17T11:00:00Z")) as Task;
    expect(next.isCompleted).toBe(false);
    expect(next.completedAt).toBeNull();
  });
});
