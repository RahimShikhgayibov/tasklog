import { MutationObserver, QueryClient } from "@tanstack/react-query";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { dropWaiting, openGate } from "../api/gate";
import { keys, taskWriteOptions } from "../api/hooks";
import type { Area, CalendarEvents, Task } from "../api/types";
import { readMeetings } from "./meetings";
import { at, brokenStorage, fakeStorage, testTask } from "./testTask";
import { clearTodayCache, keepToday, readTodayCache, saveTodayCache, todayQueries, type TodayCache } from "./todayCache";
import { forgetUser, serverAwake, startWaking, stillWaiting, warnBeforeLeaving } from "./waking";

const KEY = "tasklog.todayCache";
const now = new Date(at(10, 40));
const day = "2026-12-22";
const report = testTask("a", { dueAt: at(23, 59) });
const kept: TodayCache = { savedAt: at(10, 38), day, data: { open: [report], done: [] } };

const openKey = keys.taskList(todayQueries(now).open);
const doneKey = keys.taskList(todayQueries(now).done);
const tick = () => new Promise((r) => setTimeout(r, 0));

let qc: QueryClient;

beforeEach(() => {
  vi.stubGlobal("localStorage", fakeStorage());
  qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
});
afterEach(() => {
  dropWaiting();
  vi.unstubAllGlobals();
});

describe("the kept 'Bu gün'", () => {
  it("is read back on its own day only", () => {
    saveTodayCache(kept);
    expect(readTodayCache(day)).toEqual(kept);
    expect(readTodayCache("2026-12-23")).toBeNull();
    clearTodayCache();
    expect(readTodayCache(day)).toBeNull();
  });

  it.each(["", "{", "null", "[]", `{"day":"${day}"}`, `{"day":"${day}","savedAt":"x","data":{"open":[],"done":[]}}`])(
    "a damaged value is ignored: %s",
    (text) => {
      localStorage.setItem(KEY, text);
      expect(readTodayCache(day)).toBeNull();
    },
  );

  it.each([
    ["missing", undefined],
    ["full or blocked", brokenStorage],
  ])("nothing fails when storage is %s", (_, storage) => {
    vi.stubGlobal("localStorage", storage);
    expect(() => saveTodayCache(kept)).not.toThrow();
    expect(() => clearTodayCache()).not.toThrow();
    expect(readTodayCache(day)).toBeNull();
    expect(startWaking(qc, now)).toBeNull();
  });
});

describe("keepToday", () => {
  const load = (queryKey: readonly unknown[], data: unknown) => qc.fetchQuery({ queryKey, queryFn: () => data });

  it("writes after every load, once both lists are there", async () => {
    keepToday(qc, () => now);
    await load(openKey, [report]);
    expect(readTodayCache(day)).toBeNull();
    await load(doneKey, []);
    expect(readTodayCache(day)?.data).toMatchObject({ open: [report], done: [] });
    const sport = { id: "a", categoryId: "c", name: "İdman", color: "#4D7C0F", icon: "pulse", order: 1 };
    await load(keys.areas, [sport]);
    expect(readTodayCache(day)?.data.areas).toEqual([sport]);
    await load(keys.plannerSettings, { focusStart: "10:00" });
    expect(readTodayCache(day)?.data.settings).toEqual({ focusStart: "10:00" });
  });

  it("does not write an optimistic change, nor anything once stopped", async () => {
    const stop = keepToday(qc, () => now);
    await load(openKey, [report]);
    await load(doneKey, []);
    qc.setQueryData(openKey, [{ ...report, isCompleted: true }]);
    expect(readTodayCache(day)?.data.open[0]!.isCompleted).toBe(false);
    stop();
    clearTodayCache();
    await load(doneKey, []);
    expect(readTodayCache(day)).toBeNull();
  });

  it("keeps the meetings only when Google could be read", async () => {
    keepToday(qc, () => now);
    const good: CalendarEvents = { events: [{ title: "Görüş", start: at(11), end: at(12) }], lastSyncAt: at(10, 40), error: null };
    await load(keys.calendarEvents(day), good);
    await load(keys.calendarEvents(day), { events: [], lastSyncAt: at(10, 40), error: "Google cavab vermədi" });
    expect(readMeetings(day)?.events).toEqual(good.events);
    await load(keys.calendarEvents(day), null); // 404: no Google Calendar
    expect(readMeetings(day)?.events).toEqual(good.events);
  });
});

describe("while the server wakes up", () => {
  let sent: string[];

  beforeEach(() => {
    sent = [];
    vi.stubGlobal("fetch", async (url: string, init?: RequestInit) => {
      sent.push(`${init?.method ?? "GET"} ${url}`);
      return new Response(JSON.stringify({ ...report, isCompleted: true }), { status: 200 });
    });
  });

  const complete = () => new MutationObserver(qc, taskWriteOptions(qc).complete).mutate(report.id).catch(() => {});
  const shown = () => qc.getQueryData<Task[]>(openKey)![0]!;

  it("the sidebar's areas are kept too", () => {
    const areas: Area[] = [{ id: "a", categoryId: "c", name: "İdman", color: "#4D7C0F", icon: "pulse", order: 1 }];
    saveTodayCache({ ...kept, data: { ...kept.data, areas } });
    startWaking(qc, now);
    expect(qc.getQueryData(keys.areas)).toEqual(areas);
  });

  it("today's kept data is shown, and a tick is sent only when the server is up", async () => {
    saveTodayCache(kept);
    expect(startWaking(qc, now)).toBe(at(10, 38));
    expect(shown()).toEqual(report);
    expect(qc.getQueryData(keys.task("a"))).toEqual(report); // for the details
    expect(qc.getQueryState(openKey)!.isInvalidated).toBe(true); // to be loaded again

    void complete();
    await tick();
    expect(shown().isCompleted).toBe(true);
    expect(sent).toEqual([]);
    expect(qc.isMutating()).toBe(1); // "1 dəyişiklik gözləyir"

    serverAwake(qc);
    await tick();
    expect(qc.isMutating()).toBe(0);
    expect(sent).toEqual(["POST /api/tasks/a/complete"]);
    expect(shown().isCompleted).toBe(true);
  });

  it("another day's data is not used, and nothing is held back", async () => {
    saveTodayCache({ ...kept, day: "2026-12-21" });
    expect(startWaking(qc, now)).toBeNull();
    expect(qc.getQueryData(openKey)).toBeUndefined();

    void complete();
    await tick();
    expect(sent).toHaveLength(1);
  });

  it("401: the waiting ticks are dropped and nothing of the user stays", async () => {
    saveTodayCache(kept);
    localStorage.setItem(`tasklog.meetings.${day}`, "{}");
    localStorage.setItem("tasklog.todayView", "list");
    startWaking(qc, now);
    void complete();
    void complete();
    await tick();

    forgetUser(qc);
    openGate(); // a later login
    await tick();
    expect(sent).toEqual([]);
    expect(qc.isMutating()).toBe(0);
    expect(qc.getQueryCache().getAll()).toEqual([]);
    expect(localStorage.length).toBe(1); // only how "Bu gün" is shown
  });
});

describe("changes that wait for the server", () => {
  it("count from when they are made while waking until the last one is sent", () => {
    expect(stillWaiting(false, true, 0)).toBe(false); // waking, nothing changed
    expect(stillWaiting(false, true, 2)).toBe(true);
    expect(stillWaiting(true, false, 1)).toBe(true); // awake, one still on its way
    expect(stillWaiting(true, false, 0)).toBe(false);
    expect(stillWaiting(false, false, 1)).toBe(false); // an ordinary change
  });

  it("closing the page asks first, and no longer once they are gone", () => {
    const page = new EventTarget();
    const leave = () => page.dispatchEvent(new Event("beforeunload", { cancelable: true }));
    const stop = warnBeforeLeaving(page);
    expect(leave()).toBe(false); // prevented: the browser asks
    stop();
    expect(leave()).toBe(true);
  });
});
