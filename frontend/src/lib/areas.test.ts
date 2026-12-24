import { describe, expect, it } from "vitest";
import type { Area, TaskCounts } from "../api/types";
import { areaCount, areaRowTime, areasSummary, areaToday, areaTone, plainCategories, planTaskArea } from "./areas";
import { testPlan } from "./testPlan";
import { at, testTask } from "./testTask";

const now = new Date(at(12));

describe("areaTone", () => {
  it.each([
    ["#DB2777", "health"],
    ["#db2777", "health"],
    ["#4D7C0F", "sport"],
    ["#4d7c0f", "sport"],
    ["#C2410C", "study"],
    ["#c2410c", "study"],
  ])("%s uses the %s tokens", (color, name) => {
    expect(areaTone(color)).toEqual({
      "--a": `var(--area-${name})`,
      "--a-soft": `var(--area-${name}-soft)`,
      "--a-ink": `var(--area-${name}-ink)`,
      "--a-tint": `var(--area-${name}-tint)`,
    });
  });

  it("any other color is mixed; --a itself is made in styles.css", () => {
    expect(areaTone("#0F766E")).toEqual({
      "--a-base": "#0F766E",
      "--a-soft": "color-mix(in srgb, #0F766E 14%, var(--surface))",
      "--a-ink": "color-mix(in srgb, #0F766E 70%, var(--ink))",
      "--a-tint": "color-mix(in srgb, #0F766E 40%, var(--surface))",
    });
  });
});

describe("areaToday", () => {
  const open = [
    testTask("saatsız", { createdAt: at(8, 0, 20) }),
    testTask("16:00", { dueAt: at(16) }),
    testTask("blok 10:00, son tarix 18:00", { dueAt: at(18), plannedStart: at(10), plannedEnd: at(11) }),
    testTask("14:00", { dueAt: at(14) }),
    testTask("saatsız, yeni", { createdAt: at(9, 0, 21) }),
    testTask("gecikən", { dueAt: at(23, 59, 21) }),
    testTask("gecikən, blok 15:00", { dueAt: at(9, 0, 20), plannedStart: at(15), plannedEnd: at(16) }),
  ];
  const order = ["gecikən", "gecikən, blok 15:00", "blok 10:00, son tarix 18:00", "14:00", "16:00", "saatsız", "saatsız, yeni"];
  const titles = (tasks: typeof open) => areaToday(tasks, now).rows.map((t) => t.title);

  it("overdue first, then by the block or the deadline's hour, those without a time last", () => {
    expect(titles(open)).toEqual(order);
  });

  it("the overdue ones are not in the total", () => {
    expect(areaToday(open, now)).toMatchObject({ done: 0, total: 5 });
  });

  it.each(order.slice(2))("completing \"%s\" leaves every row where it is", (title) => {
    const after = open.map((t) => (t.title === title ? { ...t, isCompleted: true, completedAt: at(12) } : t));
    expect(titles(after)).toEqual(order);
    expect(areaToday(after, now)).toMatchObject({ done: 1, total: 5 });
  });

  it("the rows show the time they are sorted by: a block's start, else the deadline's hour", () => {
    const times = ["", "15:00", "10:00", "14:00", "16:00", "", ""];
    const done = open.map((t) => ({ ...t, isCompleted: true, completedAt: at(12, 34) }));
    expect(areaToday(open, now).rows.map((t) => areaRowTime(t, now))).toEqual(times);
    expect(order.map((title) => areaRowTime(done.find((t) => t.title === title)!, now))).toEqual(times);
    expect(areaRowTime(testTask("dünən 18:00", { dueAt: at(18, 0, 21) }), now)).toBe(""); // another day's hour
  });

  it("a completed overdue task counts, and stays above today's", () => {
    const after = open.map((t) => (t.title === "gecikən" ? { ...t, isCompleted: true, completedAt: at(12) } : t));
    expect(titles(after).slice(0, 3)).toEqual(["gecikən, blok 15:00", "gecikən", "blok 10:00, son tarix 18:00"]);
    expect(areaToday(after, now)).toMatchObject({ done: 1, total: 6 });
  });

  it("nothing", () => expect(areaToday([], now)).toEqual({ rows: [], done: 0, total: 0 }));
});

it("planTaskArea: by the category, else by the plan, and only for a plan's task", () => {
  const area = (id: string): Area => ({ id, categoryId: `c-${id}`, name: id, color: "#db2777", icon: "heart", order: 0 });
  const areas = [area("a1"), area("a2")];
  const plans = [testPlan({ id: "p1", areaId: "a1" })];
  expect(planTaskArea(testTask("t", { planId: "p1", categoryId: "c-a2" }), areas, plans)?.id).toBe("a2");
  expect(planTaskArea(testTask("t", { planId: "p1", categoryId: null }), areas, plans)?.id).toBe("a1");
  expect(planTaskArea(testTask("t", { planId: "gone" }), areas, plans)).toBeUndefined();
  expect(planTaskArea(testTask("t", { categoryId: "c-a1" }), areas, plans)).toBeUndefined();
});

describe("areasSummary", () => {
  it.each([
    [1, "1-i"],
    [2, "2-si"],
    [3, "3-ü"],
    [6, "6-sı"],
    [9, "9-u"],
    [10, "10-u"],
  ])("%i done", (done, written) => {
    expect(areasSummary([{ done, total: 7 }, { done: 0, total: 5 }])).toBe(`Bu gün sahələrdə 12 iş var, ${written} edilib.`);
  });

  it("nothing done yet is said in words", () => {
    expect(areasSummary([{ done: 0, total: 2 }, { done: 0, total: 3 }])).toBe("Bu gün sahələrdə 5 iş var, hələ heç biri edilməyib.");
  });

  it("with tasks from plans it is about them", () => {
    const counts = [{ done: 4, total: 12 }];
    expect(areasSummary(counts, { done: 2, total: 9 })).toBe("Bu gün planlardan 9 iş gəlib, 2-si edilib.");
    expect(areasSummary(counts, { done: 0, total: 9 })).toBe("Bu gün planlardan 9 iş gəlib, hələ heç biri edilməyib.");
    expect(areasSummary(counts, { done: 0, total: 0 })).toBe("Bu gün sahələrdə 12 iş var, 4-ü edilib.");
  });

  it("adds the areas up, and is left out without tasks", () => {
    expect(areasSummary([{ done: 1, total: 2 }, { done: 1, total: 3 }])).toBe("Bu gün sahələrdə 5 iş var, 2-si edilib.");
    expect(areasSummary([{ done: 0, total: 0 }])).toBeNull();
    expect(areasSummary([])).toBeNull();
  });
});

describe("areas and categories", () => {
  const area: Area = { id: "a", categoryId: "c1", name: "İdman", color: "#4D7C0F", icon: "pulse", order: 1 };
  const counts: TaskCounts = { today: 0, overdue: 0, upcoming: 0, allOpen: 0, byCategory: {}, todayByCategory: { c1: { done: 1, total: 5 } } };

  it("an area is not among the plain categories", () => {
    const c1 = { id: "c1", name: "İdman", color: "#4D7C0F" };
    const c2 = { id: "c2", name: "İş", color: "#3451D1" };
    expect(plainCategories([c1, c2], [area])).toEqual([c2]);
  });

  it("its count is its category's, 0 when there is none", () => {
    expect(areaCount(area, counts)).toEqual({ done: 1, total: 5 });
    expect(areaCount({ ...area, categoryId: "c2" }, counts)).toEqual({ done: 0, total: 0 });
    expect(areaCount(area, undefined)).toEqual({ done: 0, total: 0 });
  });
});
