import { MutationObserver, QueryClient } from "@tanstack/react-query";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { Task, UpdateTaskInput } from "./types";

// A fake, slow server: every call waits until the test lets it answer.
const server = vi.hoisted(() => {
  const calls: { name: string; args: unknown[]; answer: (value?: unknown) => void; fail: (e: Error) => void }[] = [];
  const endpoint =
    (name: string) =>
    (...args: unknown[]) =>
      new Promise((resolve, reject) => calls.push({ name, args, answer: resolve, fail: reject }));
  return { calls, endpoint };
});

vi.mock("./client", () => ({
  api: {
    tasks: {
      update: server.endpoint("update"),
      complete: server.endpoint("complete"),
      reopen: server.endpoint("reopen"),
      place: server.endpoint("place"),
      setBlock: server.endpoint("setBlock"),
      get: server.endpoint("get"),
      list: server.endpoint("list"),
    },
  },
}));

const { keys, taskWriteOptions } = await import("./hooks");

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
  subTasks: [],
  createdAt: "2026-12-17T09:00:00Z",
  updatedAt: "2026-12-17T09:00:00Z",
  ...over,
});

const tick = () => new Promise((r) => setTimeout(r, 0));

let qc: QueryClient;

beforeEach(() => {
  server.calls.length = 0;
  qc = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
});

describe("task writes", () => {
  it("a quick second edit keeps the first one (the lost-update bug)", async () => {
    const original = task();
    qc.setQueryData(keys.task("t1"), original);
    const o = taskWriteOptions(qc);

    // Description saved on blur, then priority changed right after — both
    // from the same (old) copy of the task, as the detail panel does.
    void new MutationObserver(qc, o.update).mutate({ id: "t1", patch: { description: "Yeni təsvir" }, base: original });
    void new MutationObserver(qc, o.update).mutate({ id: "t1", patch: { priority: "High" }, base: original });
    await tick();

    // Writes go one at a time: the second waits for the first.
    expect(server.calls.map((c) => c.name)).toEqual(["update"]);

    server.calls[0]!.answer(task({ description: "Yeni təsvir" }));
    await tick();
    await tick();

    expect(server.calls.map((c) => c.name)).toEqual(["update", "update"]);
    const secondBody = server.calls[1]!.args[1] as UpdateTaskInput;
    expect(secondBody.priority).toBe("High");
    expect(secondBody.description).toBe("Yeni təsvir");
  });

  it("ticking a task shows at once and flips back if the server fails", async () => {
    const listKey = keys.taskList({ status: "open" });
    qc.setQueryData(listKey, [task()]);
    const o = taskWriteOptions(qc);

    const done = new MutationObserver(qc, o.complete).mutate("t1").catch(() => undefined);
    await tick();

    // Before the server answers:
    expect(qc.getQueryData<Task[]>(listKey)![0]!.isCompleted).toBe(true);

    server.calls[0]!.fail(new Error("500"));
    await done;

    expect(qc.getQueryData<Task[]>(listKey)![0]!.isCompleted).toBe(false);
  });

  it("an edit made while \"Plana qoy\" runs keeps the deadline the server moved to today", async () => {
    const yesterday = task({ dueAt: "2026-12-21T19:59:00Z" });
    qc.setQueryData(keys.task("t1"), yesterday);
    const o = taskWriteOptions(qc);

    void new MutationObserver(qc, o.place).mutate("t1");
    void new MutationObserver(qc, o.update).mutate({ id: "t1", patch: { description: "Qeyd" }, base: yesterday });
    void new MutationObserver(qc, o.update).mutate({ id: "t1", patch: { priority: "High" }, base: yesterday });
    await tick();
    server.calls[0]!.answer(task({ dueAt: "2026-12-22T19:59:00Z", plannedStart: "2026-12-22T06:00:00Z", plannedEnd: "2026-12-22T06:30:00Z" }));
    await tick();
    await tick();
    server.calls[1]!.answer(task());
    await tick();
    await tick();

    expect(server.calls.map((c) => c.name)).toEqual(["place", "update", "update"]);
    expect(server.calls[2]!.args[1]).toMatchObject({ dueAt: "2026-12-22T19:59:00Z", description: "Qeyd", priority: "High" });
  });

  it("a dropped block shows at its new place, locked, and goes back if the server refuses", async () => {
    const listKey = keys.taskList({ status: "open" });
    const before = task({ dueAt: "2030-01-01T10:00:00Z", plannedStart: "2026-12-22T06:00:00Z", plannedEnd: "2026-12-22T06:30:00Z" });
    qc.setQueryData(listKey, [before]);
    const to = { start: "2026-12-22T08:05:00.000Z", end: "2026-12-22T08:35:00.000Z" };

    const drop = new MutationObserver(qc, taskWriteOptions(qc).setBlock).mutate({ id: "t1", ...to }).catch((e: Error) => e.message);
    await tick();
    expect(server.calls.map((c) => [c.name, ...c.args])).toEqual([["setBlock", "t1", to]]);
    expect(qc.getQueryData<Task[]>(listKey)![0]).toMatchObject({ plannedStart: to.start, plannedEnd: to.end, isPlanLocked: true });

    server.calls[0]!.fail(new Error("Bu iş artıq tamamlanıb"));
    expect(await drop).toBe("Bu iş artıq tamamlanıb");
    expect(qc.getQueryData<Task[]>(listKey)![0]).toEqual(before);
  });

  it("untick right after tick reaches the server in that order", async () => {
    qc.setQueryData(keys.taskList({ status: "open" }), [task()]);
    const o = taskWriteOptions(qc);

    void new MutationObserver(qc, o.complete).mutate("t1");
    void new MutationObserver(qc, o.reopen).mutate("t1");
    await tick();
    expect(server.calls.map((c) => c.name)).toEqual(["complete"]);

    server.calls[0]!.answer({ task: task({ isCompleted: true }), nextOccurrence: null });
    await tick();
    await tick();
    expect(server.calls.map((c) => c.name)).toEqual(["complete", "reopen"]);
  });
});
