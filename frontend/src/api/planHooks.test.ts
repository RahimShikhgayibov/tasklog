import { MutationObserver, QueryClient } from "@tanstack/react-query";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { todayQueries } from "../lib/todayCache";
import { testPlan } from "../lib/testPlan";
import { testTask } from "../lib/testTask";
import type { Plan, TaskCounts } from "./types";

// A fake server: every call waits until the test lets it answer.
const server = vi.hoisted(() => {
  const calls: { name: string; answer: (value?: unknown) => void; fail: (e: Error) => void }[] = [];
  const endpoint = (name: string) => () => new Promise((resolve, reject) => calls.push({ name, answer: resolve, fail: reject }));
  return { calls, endpoint };
});

vi.mock("./client", () => ({
  api: {
    tasks: { complete: server.endpoint("complete"), reopen: server.endpoint("reopen") },
    plans: { create: server.endpoint("create"), update: server.endpoint("update"), act: server.endpoint("act"), remove: server.endpoint("remove") },
  },
}));

const { keys, planWriteOptions, taskWriteOptions } = await import("./hooks");
const tick = () => new Promise((r) => setTimeout(r, 0));

const now = new Date();
const tonight = new Date(now.getFullYear(), now.getMonth(), now.getDate(), 23, 59).toISOString();
const course = testPlan({ todayTaskId: "t1", stats: { done: 10, missed: 1, remaining: 19, endDate: "2027-01-09", streak: null, nextDate: null } });
const other = testPlan({ id: "p2" });
const task = testTask("t1", { planId: "p1", planNumber: 12, categoryId: "c1", dueAt: tonight });
const counts: TaskCounts = { today: 5, overdue: 0, upcoming: 0, allOpen: 5, byCategory: {}, todayByCategory: { c1: { done: 1, total: 5 } } };
const countsKey = [...keys.counts, "today"];

let qc: QueryClient;
const cached = (key: readonly unknown[]) => qc.getQueryData<Plan[]>(key)!;

beforeEach(() => {
  server.calls.length = 0;
  qc = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  qc.setQueryData(keys.taskList(todayQueries(now).open), [task]);
  qc.setQueryData(countsKey, counts);
  qc.setQueryData(keys.planList("a1"), [course, other]);
  qc.setQueryData(keys.planList(), [course, other]);
  qc.setQueryData(keys.plan("p1"), course);
});

describe("completing a plan's task", () => {
  it("changes the plan everywhere before the server answers, and loads the plans again after it", async () => {
    const done = new MutationObserver(qc, taskWriteOptions(qc).complete).mutate("t1");
    await tick();

    for (const plan of [cached(keys.planList("a1"))[0]!, cached(keys.planList())[0]!, qc.getQueryData<Plan>(keys.plan("p1"))!]) {
      expect(plan.stats).toMatchObject({ done: 11, remaining: 18 });
      expect(plan.strip![0]).toBe("done");
    }
    expect(cached(keys.planList("a1"))[1]).toBe(other);
    expect(qc.getQueryData<TaskCounts>(countsKey)!.todayByCategory).toEqual({ c1: { done: 2, total: 5 } });
    expect(qc.getQueryState(keys.planList("a1"))!.isInvalidated).toBe(false);

    server.calls[0]!.answer({ task, nextOccurrence: null });
    await done;
    expect(qc.getQueryState(keys.planList("a1"))!.isInvalidated).toBe(true);
  });

  it("goes back when the server fails", async () => {
    const done = new MutationObserver(qc, taskWriteOptions(qc).complete).mutate("t1").catch(() => undefined);
    await tick();
    server.calls[0]!.fail(new Error("500"));
    await done;

    expect(cached(keys.planList("a1"))).toEqual([course, other]);
    expect(qc.getQueryData(keys.plan("p1"))).toEqual(course);
    expect(qc.getQueryData(countsKey)).toEqual(counts);
  });

  it("completed and reopened, all is as before", async () => {
    const o = taskWriteOptions(qc);
    void new MutationObserver(qc, o.complete).mutate("t1");
    await tick();
    void new MutationObserver(qc, o.reopen).mutate("t1");
    await tick();
    expect(cached(keys.planList("a1"))).toEqual([course, other]);
    expect(qc.getQueryData(countsKey)).toEqual(counts);
  });
});

describe("changing a plan", () => {
  it("a new one is in the lists with the answer; a removed one is not", async () => {
    const o = planWriteOptions(qc);
    const made = testPlan({ id: "p3" });
    const create = new MutationObserver(qc, o.create).mutate(made);
    await tick();
    server.calls[0]!.answer(made);
    await create;
    expect(cached(keys.planList("a1")).map((p) => p.id)).toEqual(["p1", "p2", "p3"]);

    const remove = new MutationObserver(qc, o.remove).mutate(course);
    await tick();
    server.calls[1]!.answer();
    await remove;
    expect(cached(keys.planList()).map((p) => p.id)).toEqual(["p2", "p3"]);
    expect(qc.getQueryState(countsKey)!.isInvalidated).toBe(true);
  });

  it("the forecast of 'Gələcək' is loaded again after a plan is made, changed or removed", async () => {
    const o = planWriteOptions(qc);
    const writes = [
      () => new MutationObserver(qc, o.create).mutate(course),
      () => new MutationObserver(qc, o.update).mutate({ id: "p1", input: course }),
      () => new MutationObserver(qc, o.act).mutate({ id: "p1", action: "pause" }),
      () => new MutationObserver(qc, o.remove).mutate(course),
    ];
    for (const [i, write] of writes.entries()) {
      qc.setQueryData(keys.upcomingPlans, []);
      expect(qc.getQueryState(keys.upcomingPlans)!.isInvalidated).toBe(false);
      const written = write();
      await tick();
      server.calls[i]!.answer(course);
      await written;
      expect(qc.getQueryState(keys.upcomingPlans)!.isInvalidated).toBe(true);
    }
  });

  it("waits for a tick made just before it: a pause must not take that task away", async () => {
    void new MutationObserver(qc, taskWriteOptions(qc).complete).mutate("t1");
    void new MutationObserver(qc, planWriteOptions(qc).act).mutate({ id: "p1", action: "pause" });
    await tick();
    expect(server.calls.map((c) => c.name)).toEqual(["complete"]);
    server.calls[0]!.answer({ task, nextOccurrence: null });
    await tick();
    await tick();
    expect(server.calls.map((c) => c.name)).toEqual(["complete", "act"]);
  });
});
