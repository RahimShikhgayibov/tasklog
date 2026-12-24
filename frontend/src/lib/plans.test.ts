import { describe, expect, it } from "vitest";
import shared from "../../../shared/plan-schedule-cases.json";
import type { Plan, PlanCell, PlanSchedule, TaskCounts } from "../api/types";
import {
  areaSummary, calendarView, cellsText, courseDays, detailText, draftErrors, draftOf, fromDay, isDoneToday, kindText, missText, newDraft,
  nextText, planDays, planMeta, planRoute, plansToday, previewText, progressText, restText, routinesText, scheduleText, toPlanInput, withAreaDone,
  withPlanTaskDone, type PlanDraft,
} from "./plans";
import { testPlan as plan } from "./testPlan";
import { at, testTask } from "./testTask";

const now = new Date(at(12)); // Tuesday, 22 December 2026
const routine = (over: Partial<Plan> = {}) => plan({ kind: "Routine", length: null, strip: null, ...over });
const stats = (over: Partial<Plan["stats"]>): Plan["stats"] => ({ done: 0, missed: 0, remaining: null, endDate: null, streak: null, nextDate: null, ...over });

describe("the schedule in words", () => {
  it.each<[Partial<Plan>, string]>([
    [{ schedule: "Daily", fixedTime: "12:00", durationMinutes: 5 }, "Hər gün 12:00 · 5 dəq"],
    [{ schedule: "Weekdays", weekdays: 2 + 8 + 32, fixedTime: "07:00", durationMinutes: 30 }, "Ç.a, C.a, Ş · 07:00 · 30 dəq"],
    [{ schedule: "Weekdays", weekdays: 31, fixedTime: "15:30", durationMinutes: 45 }, "İş günləri 15:30 · 45 dəq"],
    [{ schedule: "Weekdays", weekdays: 1 + 4 + 16 + 64, fixedTime: "09:00", durationMinutes: 5 }, "B.e, Ç, C, B · 09:00 · 5 dəq"],
    [{ schedule: "EveryNDays", intervalDays: 2, timeMode: "Anytime", fixedTime: null, durationMinutes: 10 }, "2 gündən bir · gün ərzində · 10 dəq"],
    [{ schedule: "Daily", timeMode: "Anytime", fixedTime: null, durationMinutes: 10 }, "Hər gün · gün ərzində · 10 dəq"],
  ])("%j", (over, text) => expect(scheduleText(plan(over))).toBe(text));
});

it("plansToday: the plans with a task today, and how many of those are done", () => {
  const open = plan({ todayTaskId: "t1", strip: ["done", "today", "upcoming"] });
  const done = plan({ todayTaskId: "t2", strip: ["done", "done", "upcoming"] });
  const water = routine({ todayTaskId: "t3", last14: ["done", "today"] });
  const free = routine({ last14: ["done", "off"] }); // today is not its day
  expect(plansToday([open, done, water, free])).toEqual({ done: 1, total: 3 });
  expect(plansToday([withPlanTaskDone(water, "t3", true)])).toEqual({ done: 1, total: 1 });
  expect(plansToday([free])).toEqual({ done: 0, total: 0 });
});

describe("a course in words", () => {
  const daily = plan({ length: 30, startDate: "2026-12-11", stats: stats({ done: 10, missed: 1, remaining: 19, endDate: "2027-01-09" }) });
  const weekly = plan({ schedule: "Weekdays", weekdays: 42, length: 24, stats: stats({ done: 7, remaining: 17, endDate: "2027-01-30" }) });

  it("is counted in days when it is daily, else in times", () => {
    expect([kindText(daily), progressText(daily), restText(daily)]).toEqual(["Kurs · 30 gün", "10/30 gün", "19 gün qalıb · 9 Yan bitir"]);
    expect([kindText(weekly), progressText(weekly), restText(weekly)]).toEqual(["Kurs · 24 dəfə", "7/24 dəfə", "17 qalıb · 30 Yan bitir"]);
    expect(restText({ ...daily, status: "Finished" })).toBe("9 Yan bitib");
  });

  it("with its days", () => {
    expect(detailText(daily)).toBe("Kurs · 30 gün · 11 Dek – 9 Yan");
    expect(detailText(routine({ startDate: "2026-12-22" }))).toBe("Rutin · 22 Dek-dən");
    expect(["2027-01-05", "2027-02-01", "2027-05-09", "2027-06-01", "2027-08-02", "2027-09-03", "2027-10-04"].map(fromDay)).toEqual([
      "5 Yan-dan", "1 Fev-dən", "9 May-dan", "1 İyun-dan", "2 Avq-dan", "3 Sen-dən", "4 Okt-dan",
    ]);
  });

  it("when a day is missed", () => {
    expect(missText(daily)).toBe("Keçilir, sabaha düşmür");
    expect(missText({ ...daily, onMiss: "MoveToNext" })).toBe("Sabaha keçir, kurs uzanır");
    expect(missText(routine({ onMiss: "MoveToNext" }))).toBe("Sabaha keçir");
  });

  it("the next day, by its name within a week", () => {
    const next = (nextDate: string | null, over: Partial<Plan> = {}) => nextText(plan({ fixedTime: "07:00", stats: stats({ nextDate }), ...over }), now);
    expect(next("2026-12-24")).toBe("Növbəti: C.a 07:00");
    expect(next("2026-12-28")).toBe("Növbəti: B.e 07:00");
    expect(next("2026-12-29")).toBe("Növbəti: 29 Dek 07:00");
    expect(next("2026-12-27", { fixedTime: null })).toBe("Növbəti: B");
    expect(next(null)).toBeNull();
  });
});

describe("an area's plans in words", () => {
  const plans = [
    plan({ id: "c1" }),
    plan({ id: "c2", status: "Paused" }),
    plan({ id: "c3", status: "Finished" }),
    routine({ id: "r1", stats: stats({ streak: 12 }) }),
    routine({ id: "r2", stats: stats({ streak: 3 }) }),
    routine({ id: "r3", stats: stats({ streak: 0 }) }),
    routine({ id: "r4", status: "Finished", stats: stats({ streak: 40 }) }),
  ];

  it("under its name", () => {
    expect(areaSummary(plans, { done: 1, total: 5 })).toBe("2 kurs · 3 rutin · bu gün 1/5 edildi");
    expect(areaSummary(plans.slice(0, 1), { done: 0, total: 0 })).toBe("1 kurs · bu gün iş yoxdur");
    expect(areaSummary([], { done: 1, total: 5 })).toBe("bu gün 1/5 edildi");
    expect(areaSummary([], { done: 0, total: 0 })).toBe("bu gün iş yoxdur");
  });

  it("the routines on its card", () => {
    expect(routinesText(plans)).toBe("3 rutin · ən uzun seriya 12 gün");
    expect(routinesText([routine({ stats: stats({ streak: 9 }) })])).toBe("1 rutin · seriya 9 gün");
    expect(routinesText(plans.slice(0, 3))).toBeNull();
  });

  it("beside a task of today", () => {
    const list = [plan({ id: "c", length: 30 }), routine({ id: "r" })];
    expect(planMeta(testTask("a", { planId: "c", planNumber: 11 }), list)).toBe("kurs · 11/30");
    expect(planMeta(testTask("b", { planId: "r" }), list)).toBe("rutin");
    expect(planMeta(testTask("c"), list)).toBeNull();
    expect(planMeta(testTask("d", { planId: "elsewhere" }), list)).toBeNull();
  });
});

describe("counting plan days as the server does", () => {
  it.each(shared.cases)("$name", ({ schedule, weekdays = null, intervalDays = null, startDate, today, length, days, end }) => {
    const all = planDays({ schedule: schedule as PlanSchedule, weekdays, intervalDays, startDate }, today, length);
    expect(all.slice(0, days.length)).toEqual(days);
    expect(all).toHaveLength(length);
    expect(all.at(-1)).toBe(end);
  });

  it("no weekday, no days", () => expect(planDays({ schedule: "Weekdays", weekdays: 0, intervalDays: null, startDate: "2026-12-22" }, "2026-12-22", 5)).toEqual([]));
});

describe("the form", () => {
  const draft = (over: Partial<PlanDraft> = {}): PlanDraft => ({ ...newDraft("a1", now), title: "Dərman", fixedTime: "12:00", ...over });

  it("the preview of a course and of a routine", () => {
    expect(previewText(draft(), now)).toEqual({ title: "30 tapşırıq yaranacaq", text: "22 Dek – 20 Yan · hər gün 12:00 · \"Bu gün\"ə özü düşəcək" });
    expect(previewText(draft({ schedule: "Weekdays", weekdays: 42, length: 5 }), now)?.text).toBe("22 Dek – 31 Dek · Ç.a, C.a, Ş · 12:00 · \"Bu gün\"ə özü düşəcək");
    expect(previewText(draft({ length: 1 }), now)?.text).toMatch(/^22 Dek · hər gün/);
    expect(previewText(draft({ kind: "Routine", schedule: "Weekdays", weekdays: 31 }), now)).toEqual({
      title: "Hər plan günü bir tapşırıq",
      text: "22 Dek-dən · iş günləri 12:00 · \"Bu gün\"ə özü düşəcək",
    });
    expect(previewText(draft({ title: "" }), now)).not.toBeNull(); // the name is not in it
    expect(previewText(draft({ schedule: "Weekdays" }), now)).toBeNull();
  });

  it("an edited course counts what is left of it", () => {
    const days = [{ date: "2026-12-20", status: "done" }, { date: "2026-12-21", status: "missed" }, { date: "2026-12-22", status: "today" }] as const;
    const started = plan({ length: 5, startDate: "2026-12-20", stats: stats({ done: 1, missed: 1, remaining: 3 }), days: [...days] });
    const d = draftOf(started);
    expect(courseDays(d, now, started)).toEqual(["2026-12-22", "2026-12-23", "2026-12-24"]);
    expect(courseDays({ ...d, onMiss: "MoveToNext" }, now, started)).toHaveLength(4);
    // Today's task stays although today is no longer a plan day.
    expect(courseDays({ ...d, schedule: "Weekdays", weekdays: 1 }, now, started)).toEqual(["2026-12-22", "2026-12-28", "2027-01-04"]);
    const doneToday = { ...started, days: [days[0], days[1], { date: "2026-12-22", status: "done" as const }], stats: stats({ done: 2, missed: 1 }) };
    expect(courseDays(d, now, doneToday)).toEqual(["2026-12-23", "2026-12-24"]);
    expect(previewText({ ...d, length: 3 }, now, doneToday)?.title).toBe("Kurs bitəcək");
  });

  it("what is wrong", () => {
    expect(draftErrors(draft(), { now })).toEqual({});
    expect(draftErrors(draft({ title: "  " }), { now })).toEqual({ title: "Ad boş ola bilməz." });
    expect(draftErrors(draft({ schedule: "Weekdays" }), { now })).toEqual({ weekdays: "Ən azı bir həftə günü seç." });
    expect(draftErrors(draft({ fixedTime: "" }), { now })).toHaveProperty("fixedTime");
    expect(draftErrors(draft({ fixedTime: "", timeMode: "Anytime" }), { now })).toEqual({});
    expect(draftErrors(draft({ startDate: "2026-12-21" }), { now })).toHaveProperty("startDate");
    expect(draftErrors(draft({ startDate: "2027-02-20" }), { now })).toEqual({}); // 60 days
    expect(draftErrors(draft({ startDate: "2027-02-21" }), { now })).toHaveProperty("startDate");
    expect(draftErrors(draft({ startDate: "" }), { now })).toHaveProperty("startDate");

    const started = plan({ startDate: "2026-12-01", stats: stats({ done: 3, missed: 2 }) });
    expect(draftErrors({ ...draftOf(started), length: 5 }, { now, plan: started })).toEqual({}); // its old start is fine
    expect(draftErrors({ ...draftOf(started), length: 4 }, { now, plan: started }).length).toMatch(/^Kursun artıq 5 dəfəsi/);
    expect(draftErrors({ ...draftOf(started), length: 4, onMiss: "MoveToNext" }, { now, plan: started })).toEqual({});
  });

  it("sends only what goes with the choices", () => {
    expect(toPlanInput(draft({ title: " Dərman ", weekdays: 3 }))).toMatchObject({ title: "Dərman", weekdays: null, intervalDays: null, fixedTime: "12:00", length: 30 });
    expect(toPlanInput(draft({ kind: "Routine", schedule: "EveryNDays", timeMode: "Anytime" }))).toMatchObject({ intervalDays: 2, fixedTime: null, length: null });
  });
});

describe("the squares", () => {
  it("in words", () => {
    expect(cellsText(["done", "done", "missed", "today", "upcoming", "upcoming", "off"])).toBe("2 edildi, 1 buraxıldı, bu gün, 2 qarşıda");
  });

  const strip: PlanCell[] = ["done", "missed", "today", "upcoming"];
  const course = plan({ todayTaskId: "t", strip, stats: stats({ done: 1, missed: 1, remaining: 2 }), days: [{ date: "2026-12-21", status: "missed" }, { date: "2026-12-22", status: "today" }] });
  const last14: PlanCell[] = ["off", "missed", "done", "done", "today"];
  const water = routine({ todayTaskId: "t", last14, stats: stats({ done: 2, missed: 1, streak: 2 }) });

  it("completing today's task changes the course at once, reopening puts it back", () => {
    const done = withPlanTaskDone(course, "t", true);
    expect(done.strip).toEqual(["done", "missed", "done", "upcoming"]);
    expect(done.stats).toMatchObject({ done: 2, missed: 1, remaining: 1, streak: null });
    expect(done.days!.at(-1)!.status).toBe("done");
    expect(withPlanTaskDone(done, "t", false)).toEqual(course);
  });

  it("the streak of a routine grows with today", () => {
    const done = withPlanTaskDone(water, "t", true);
    expect([done.last14!.at(-1), done.stats.streak, isDoneToday(done), isDoneToday(water)]).toEqual(["done", 3, true, false]);
    expect(withPlanTaskDone(done, "t", false)).toEqual(water);
  });

  it("nothing for another task, or when it is so already", () => {
    expect(withPlanTaskDone(course, "x", true)).toBe(course);
    expect(withPlanTaskDone(course, "t", false)).toBe(course);
    const done = withPlanTaskDone(course, "t", true);
    expect(withPlanTaskDone(done, "t", true)).toBe(done);
  });
});

describe("an area's number", () => {
  const counts: TaskCounts = { today: 3, overdue: 1, upcoming: 0, allOpen: 4, byCategory: {}, todayByCategory: { c: { done: 1, total: 4 } } };
  const number = (over: Parameters<typeof testTask>[1], isDone: boolean) => withAreaDone(counts, testTask("t", { categoryId: "c", ...over }), isDone, now).todayByCategory!.c;

  it("counts today's task, and an overdue one once it is done", () => {
    expect(number({}, true)).toEqual({ done: 2, total: 4 });
    expect(number({ isCompleted: true }, false)).toEqual({ done: 0, total: 4 });
    expect(number({ dueAt: at(9, 0, 20) }, true)).toEqual({ done: 2, total: 5 });
    expect(number({ isCompleted: true }, true)).toEqual({ done: 1, total: 4 });
    expect(number({ categoryId: "other" }, true)).toEqual({ done: 1, total: 4 });
  });
});

describe("the calendar", () => {
  const upcoming = planDays({ schedule: "Daily", weekdays: null, intervalDays: null, startDate: "2026-12-23" }, "2026-12-23", 18);
  const course = plan({ startDate: "2026-12-11", length: 30, upcoming, days: [{ date: "2026-12-11", status: "done" }, { date: "2026-12-12", status: "missed" }, { date: "2026-12-22", status: "today" }] });
  const cell = (view: ReturnType<typeof calendarView>, key: string) => view.days.find((d) => d.key === key)?.cell;

  it("a course of up to six weeks is shown whole, in whole weeks from Monday", () => {
    const view = calendarView(course, 0, now);
    expect([view.title, view.paging, view.days[0]!.key, view.days.at(-1)!.key]).toEqual(["Dekabr – Yanvar", null, "2026-12-07", "2027-01-10"]);
    expect(["2026-12-10", "2026-12-11", "2026-12-12", "2026-12-22", "2026-12-23", "2027-01-09", "2027-01-10"].map((d) => cell(view, d))).toEqual(
      ["off", "done", "missed", "today", "upcoming", "upcoming", "off"],
    );
  });

  it("a routine is shown by months, from the current one", () => {
    const water = routine({ startDate: "2026-11-20", days: course.days, upcoming });
    expect(calendarView(water, 0, now)).toMatchObject({ title: "Dekabr", paging: { back: true, forward: true } });
    expect(calendarView(water, -1, now)).toMatchObject({ title: "Noyabr", paging: { back: false, forward: true } });
    expect(calendarView(water, 1, now)).toMatchObject({ title: "Yanvar 2027", paging: { back: true, forward: false } });
    expect(calendarView(water, 0, now).days[0]!.key).toBe("2026-11-30");
  });

  it("a longer course too", () => {
    const long = { ...course, upcoming: planDays(course, "2026-12-23", 60) };
    expect(calendarView(long, 0, now)).toMatchObject({ title: "Dekabr", paging: { back: false, forward: true } });
  });
});

it("what an address shows", () => {
  expect(["/areas/a", "/areas/a/plans/new", "/areas/a/plans/p", "/areas/a/plans/p/edit"].map(planRoute)).toEqual([
    {}, { form: "new" }, { planId: "p", form: undefined }, { planId: "p", form: "edit" },
  ]);
});
