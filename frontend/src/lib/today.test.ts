import { describe, expect, it } from "vitest";
import type { Task } from "../api/types";
import {
  dueInTodaysPlan,
  emptyPlanSummary,
  groupToday,
  isFromEarlierDay,
  lateLabel,
  leftoverTitle,
  moveDue,
  overdueCount,
  rowTime,
  todaySummary,
  unplannedLine,
} from "./today";

const now = new Date(2026, 11, 22, 14, 0); // Tuesday 14:00, local time
const at = (day: number, h: number, m = 0) => new Date(2026, 11, day, h, m).toISOString();

const task = (id: string, over: Partial<Task> = {}): Task => ({
  id,
  title: id,
  description: null,
  priority: "Medium",
  dueAt: at(22, 23, 59),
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
  createdAt: at(20, 9),
  updatedAt: at(20, 9),
  ...over,
});
const block = (day: number, h: number, m: number, minutes: number) => ({
  plannedStart: at(day, h, m),
  plannedEnd: new Date(new Date(2026, 11, day, h, m).getTime() + minutes * 60_000).toISOString(),
});
const done = { isCompleted: true, completedAt: at(22, 12, 5) };
const ids = (list: Task[]) => list.map((t) => t.id);

describe("groupToday", () => {
  it("splits into planned (by start), unplanned (order kept) and done", () => {
    const g = groupToday(
      [
        task("c"),
        task("late", block(22, 15, 0, 30)),
        task("a"),
        task("early", block(22, 10, 0, 90)),
        task("finished", done),
      ],
      now,
    );
    expect(ids(g.planned)).toEqual(["early", "late"]);
    expect(ids(g.unplanned)).toEqual(["c", "a"]);
    expect(ids(g.done)).toEqual(["finished"]);
    expect(g.overdue).toEqual([]);
  });

  it("a task ticked a moment ago is done at once, whatever list and block it has", () => {
    const g = groupToday([task("x", { ...block(22, 10, 0, 90), ...done })], now);
    expect(ids(g.done)).toEqual(["x"]);
    expect(g.planned).toEqual([]);
    expect(g.done[0]!.plannedStart).toBe(at(22, 10)); // it keeps its block, for the plan view
  });

  it("another day's block does not count as planned", () => {
    expect(ids(groupToday([task("x", block(21, 10, 0, 90))], now).unplanned)).toEqual(["x"]);
  });

  it("overdue = the deadline was before today, not merely earlier today", () => {
    const g = groupToday(
      [task("yesterday", { dueAt: at(21, 23, 59) }), task("midnight", { dueAt: at(22, 0) }), task("morning", { dueAt: at(22, 9) })],
      now,
    );
    expect(ids(g.overdue)).toEqual(["yesterday"]);
    expect(ids(g.unplanned)).toEqual(["midnight", "morning"]);
  });

  it("an overdue task with a block today is in the plan as well", () => {
    const g = groupToday([task("x", { dueAt: at(21, 18), ...block(22, 15, 0, 30) })], now);
    expect(ids(g.overdue)).toEqual(["x"]);
    expect(ids(g.planned)).toEqual(["x"]);
    expect(g.unplanned).toEqual([]);
  });

  it("a task just moved to tomorrow leaves at once; one in both lists is shown once", () => {
    const twice = task("x");
    const g = groupToday([task("moved", { dueAt: at(23, 23, 59) }), task("noDate", { dueAt: null }), twice, twice], now);
    expect(ids(g.unplanned)).toEqual(["x"]);
  });
});

describe("todaySummary", () => {
  const summary = (...tasks: Task[]) => todaySummary(groupToday(tasks, now), now);

  it("counts open and done, adds up the plan", () => {
    expect(
      summary(task("a", block(22, 10, 0, 90)), task("b", block(22, 15, 0, 240)), task("c"), task("d", done), task("e", done)),
    ).toBe("5 iş · 5 saat 30 dəq planlı · 2 tamamlandı");
  });

  it("with tasks from plans: how many of them, instead of the hours", () => {
    const fromPlan = (id: string, over: Partial<Task> = {}) => task(id, { planId: "p1", ...over });
    expect(summary(task("a", block(22, 10, 0, 90)), fromPlan("b", block(22, 12, 0, 5)), fromPlan("c"), fromPlan("d", done), task("e", done))).toBe(
      "5 iş · 3-ü planlardan · 2 tamamlandı",
    );
    // One of an earlier day is not in the number.
    expect(summary(task("a", block(22, 10, 0, 90)), fromPlan("old", { dueAt: at(21, 12) }))).toBe("1 iş · 1 saat 30 dəq planlı · 0 tamamlandı");
  });

  it("leaves the plan out when there is none", () => {
    expect(summary(task("a"), task("b", done))).toBe("2 iş · 1 tamamlandı");
    expect(summary()).toBe("0 iş · 0 tamamlandı");
  });

  it("a done task's block is no longer planned time", () => {
    expect(summary(task("a", { ...block(22, 10, 0, 90), ...done }), task("b", block(22, 15, 0, 45)))).toBe(
      "2 iş · 45 dəq planlı · 1 tamamlandı",
    );
  });

  it("overdue tasks are not counted", () => {
    expect(summary(task("old", { dueAt: at(21, 23, 59) }), task("a", block(22, 15, 0, 120)))).toBe(
      "1 iş · 2 saat planlı · 0 tamamlandı",
    );
  });
});

describe("moveDue", () => {
  it("keeps the time of day", () => {
    expect(moveDue(at(20, 18, 30), 0, now)).toBe(at(22, 18, 30));
    expect(moveDue(at(20, 18, 30), 1, now)).toBe(at(23, 18, 30));
  });

  it("without a time stays 23:59 local", () => {
    expect(moveDue(at(21, 23, 59), 0, now)).toBe(at(22, 23, 59));
    expect(moveDue(at(21, 23, 59), 1, now)).toBe(at(23, 23, 59));
  });

  it("works right at the edges of the day and the month", () => {
    expect(moveDue(at(21, 9), 0, new Date(2026, 11, 22, 0, 0))).toBe(at(22, 9));
    expect(moveDue(at(21, 9), 0, new Date(2026, 11, 22, 23, 59, 59))).toBe(at(22, 9));
    expect(moveDue(at(21, 0, 0), 1, now)).toBe(at(23, 0, 0));
    expect(moveDue(at(30, 9), 1, new Date(2026, 11, 31, 12, 0))).toBe(new Date(2027, 0, 1, 9, 0).toISOString());
  });

  it("the moved task is no longer overdue", () => {
    const old = task("x", { dueAt: at(18, 9) });
    expect(isFromEarlierDay(old, now)).toBe(true);
    expect(isFromEarlierDay({ ...old, dueAt: moveDue(old.dueAt!, 0, now) }, now)).toBe(false);
  });
});

describe("lateLabel and overdueCount", () => {
  const due = (day: number, h: number, m = 0) => task("x", { dueAt: at(day, h, m) });

  it("counts calendar days, not hours", () => {
    expect(lateLabel(due(21, 0), now)).toBe("dünəndən");
    expect(lateLabel(due(21, 23, 59), now)).toBe("dünəndən");
    expect(lateLabel(due(20, 23, 59), now)).toBe("2 gündür");
    expect(lateLabel(due(12, 9), now)).toBe("10 gündür");
  });

  it("nothing for today's, done or undated tasks", () => {
    expect(lateLabel(due(22, 9), now)).toBeNull();
    expect(lateLabel(task("x", { dueAt: at(20, 9), ...done }), now)).toBeNull();
    expect(lateLabel(task("x", { dueAt: null }), now)).toBeNull();
  });

  it("the heading says yesterday only when all are from yesterday", () => {
    expect(overdueCount([due(21, 9), due(21, 23, 59)], now)).toBe("2 iş dünəndən qalıb");
    expect(overdueCount([due(21, 9), due(19, 9)], now)).toBe("2 iş əvvəlki günlərdən qalıb");
  });
});

describe("rowTime", () => {
  it("on Bu gün: only the hour, without the day", () => {
    expect(rowTime(task("x", { dueAt: at(22, 18) }), true, now)).toBe("18:00");
  });

  it("on Bu gün: empty without a time (23:59)", () => {
    expect(rowTime(task("x"), true, now)).toBe("");
  });

  it("on Bu gün: the plan block instead of the deadline", () => {
    expect(rowTime(task("x", { dueAt: at(22, 18), ...block(22, 10, 0, 90) }), true, now)).toBe("10:00–11:30");
    expect(rowTime(task("x", block(22, 10, 0, 90)), true, now)).toBe("10:00–11:30");
  });

  it("on Bu gün: another day's block and another day's hour are not shown", () => {
    expect(rowTime(task("x", { dueAt: at(21, 18), ...block(21, 10, 0, 90) }), true, now)).toBe("");
  });

  it("on other screens: the day as before", () => {
    expect(rowTime(task("x", { dueAt: at(23, 9), ...block(22, 10, 0, 90) }), false, now)).toBe("Sabah, 09:00");
    expect(rowTime(task("x", { dueAt: null }), false, now)).toBe("");
  });

  it("completed: when it was completed", () => {
    expect(rowTime(task("x", done), true, now)).toBe("12:05");
  });
});

describe("beside the plan", () => {
  const settings = { focusStart: "10:00", focusEnd: "15:00", defaultMinutes: { deep: 90, quick: 30, normal: 30 } };
  const yesterday = (id: string) => task(id, { dueAt: at(21, 18) });

  it("the empty plan counts Dərin and Vacib tasks with their lengths, overdue included, Adi not", () => {
    const g = groupToday(
      [
        yesterday("late"), // 30
        task("deep", { kind: "Deep" }), // 90
        task("own", { estimateMinutes: 45 }),
        task("adi", { kind: "Normal", estimateMinutes: 120 }),
        task("finished", done),
      ],
      now,
    );
    expect(emptyPlanSummary(g, settings)).toBe("3 iş, təxminən 2 saat 45 dəq");
  });

  it("nothing to plan: no summary", () => {
    expect(emptyPlanSummary(groupToday([task("adi", { kind: "Normal" })], now), settings)).toBeNull();
  });

  it("the phone's line", () => {
    expect(unplannedLine([], [task("a")], now)).toBe("1 iş plansızdır");
    expect(unplannedLine([yesterday("a"), yesterday("b")], [task("c"), task("d"), task("e")], now)).toBe(
      "5 iş plansızdır · 2-si dünəndən",
    );
    const three = [yesterday("a"), yesterday("b"), task("c", { dueAt: at(18, 9) })];
    expect(unplannedLine(three, [], now)).toBe("3 iş plansızdır · 3-ü əvvəlki günlərdən");
    const many = (n: number) => Array.from({ length: n }, (_, i) => yesterday(String(i)));
    expect([1, 6, 9, 10, 20, 26, 40].map((n) => unplannedLine(many(n), [], now).match(/-(\S+)/)![1])).toEqual(
      ["i", "sı", "u", "u", "si", "sı", "ı"],
    );
  });

  it("the heading of the leftover group", () => {
    expect(leftoverTitle([yesterday("a")], now)).toBe("Dünəndən qalanlar");
    expect(leftoverTitle([task("c", { dueAt: at(18, 9) })], now)).toBe("Əvvəlki günlərdən qalanlar");
  });
});

it("dueInTodaysPlan: earlier days move to today, no deadline becomes today, today's stays", () => {
  expect(dueInTodaysPlan(at(20, 18, 30), now)).toBe(at(22, 18, 30));
  expect(dueInTodaysPlan(at(21, 23, 59), now)).toBe(at(22, 23, 59));
  expect(dueInTodaysPlan(null, now)).toBe(at(22, 23, 59));
  expect(dueInTodaysPlan(at(22, 9), now)).toBe(at(22, 9));
});
