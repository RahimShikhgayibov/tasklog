import { MutationObserver, QueryClient, type UseMutationResult } from "@tanstack/react-query";
import { renderToStaticMarkup } from "react-dom/server";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import type { Task } from "../api/types";
import { blockAt } from "../lib/dayGrid";
import { at, testTask } from "../lib/testTask";
import { TimeCard, TimeForm } from "./TimeCard";

const requests: { url: string; method?: string; body?: string }[] = [];
const { keys, taskWriteOptions } = await import("../api/hooks");

// A course's task of 5 minutes: a chip, which cannot be dragged.
const pill = testTask("Dərman", { planId: "p1", plannedStart: at(12), plannedEnd: at(12, 5) });

beforeEach(() => {
  requests.length = 0;
  vi.useFakeTimers({ now: new Date(at(9)), toFake: ["Date"] });
  vi.stubGlobal("fetch", (url: string, init: RequestInit) => {
    requests.push({ url, method: init.method, body: init.body as string });
    return new Promise(() => {});
  });
});
afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

const idle = { error: null, isPending: false } as UseMutationResult<never, Error, never>;
const card = (task: Task) =>
  renderToStaticMarkup(<TimeCard task={task} place={idle as never} setLock={idle as never} setBlock={idle as never} />);

it("any task with a block today has 'Saatı dəyiş'", () => {
  expect(card(pill)).toContain("Saatı dəyiş");
  expect(card(testTask("Öz işim", { plannedStart: at(15), plannedEnd: at(16) }))).toContain("Saatı dəyiş");
  expect(card(testTask("Plansız", { planId: "p1" }))).not.toContain("Saatı dəyiş");
});

it("asks for the start in steps of five minutes", () => {
  const form = renderToStaticMarkup(<TimeForm start="12:00" onSave={() => {}} onClose={() => {}} />);
  expect(form).toMatch(/<input type="time"[^>]* step="300"[^>]* value="12:00"/);
});

it("saving puts the block there with its length, and shows it locked at once", async () => {
  const qc = new QueryClient();
  const list = keys.taskList({ status: "open" });
  qc.setQueryData(list, [pill]);

  void new MutationObserver(qc, taskWriteOptions(qc).setBlock).mutate({ id: pill.id, ...blockAt(pill, "14:30") });

  await vi.waitFor(() => expect(requests).toHaveLength(1));
  expect(requests[0]).toMatchObject({ url: expect.stringMatching(/\/tasks\/Dərman\/block$/), method: "PUT" });
  expect(JSON.parse(requests[0]!.body!)).toEqual({ start: at(14, 30), end: at(14, 35) });
  expect(qc.getQueryData<Task[]>(list)![0]).toMatchObject({ plannedStart: at(14, 30), plannedEnd: at(14, 35), isPlanLocked: true });
});
