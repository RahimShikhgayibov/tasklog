import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { CalendarEvents } from "../api/types";
import { gridHours, layoutBlocks } from "./dayGrid";
import { clearMeetings, meetingBlocks, meetingsView, readMeetings, saveMeetings } from "./meetings";
import { at, brokenStorage, fakeStorage } from "./testTask";

const day = "2026-12-22";
const standup = { title: "Komanda görüşü", start: at(11), end: at(12) };
const saved = { savedAt: at(8, 15), events: [standup] };
const answer = (over: Partial<CalendarEvents> = {}): CalendarEvents => ({ events: [], lastSyncAt: at(8, 15), error: null, ...over });

beforeEach(() => vi.stubGlobal("localStorage", fakeStorage()));
afterEach(() => vi.unstubAllGlobals());

describe("the meetings kept on this device", () => {
  it("are written under the day and read back", () => {
    saveMeetings(day, saved);
    expect(localStorage.getItem("tasklog.meetings.2026-12-22")).toBe(JSON.stringify(saved));
    expect(readMeetings(day)).toEqual(saved);
    expect(readMeetings("2026-12-23")).toBeNull();
  });

  it("only today's stay: older days go when a new one is written", () => {
    vi.stubGlobal(
      "localStorage",
      fakeStorage({ "tasklog.meetings.2026-12-20": "x", "tasklog.meetings.2026-12-21": "y", "tasklog.todayView": "list" }),
    );
    saveMeetings(day, saved);
    expect(localStorage.getItem("tasklog.meetings.2026-12-20")).toBeNull();
    expect(localStorage.getItem("tasklog.meetings.2026-12-21")).toBeNull();
    expect(localStorage.getItem("tasklog.todayView")).toBe("list");
    expect(readMeetings(day)).toEqual(saved);
  });

  it("all go on logging out, and nothing else does", () => {
    saveMeetings(day, saved);
    localStorage.setItem("tasklog.todayView", "list");
    clearMeetings();
    expect(readMeetings(day)).toBeNull();
    expect(localStorage.getItem("tasklog.todayView")).toBe("list");
  });

  it.each(["{", "null", "[]", '{"savedAt":"x","events":[]}', '{"savedAt":"2026-12-22T04:15:00Z"}'])("ignore a damaged value: %s", (text) => {
    localStorage.setItem("tasklog.meetings.2026-12-22", text);
    expect(readMeetings(day)).toBeNull();
  });

  it.each([
    ["missing", undefined],
    ["blocked", brokenStorage],
  ])("do not fail when storage is %s", (_, storage) => {
    vi.stubGlobal("localStorage", storage);
    expect(() => saveMeetings(day, saved)).not.toThrow();
    expect(() => clearMeetings()).not.toThrow();
    expect(readMeetings(day)).toBeNull();
  });
});

describe("meetingsView", () => {
  it("Google was read: its meetings, whatever is kept", () => {
    const other = { ...standup, title: "Başqa" };
    expect(meetingsView(answer({ events: [other] }), saved)).toEqual({ meetings: [other], lost: null });
  });

  it("404 (no Google Calendar here) or not loaded: no meetings and no banner", () => {
    expect(meetingsView(null, saved)).toEqual({ meetings: [], lost: null });
    expect(meetingsView(undefined, saved)).toEqual({ meetings: [], lost: null });
  });

  it("an error after it has worked: the kept meetings and since when", () => {
    expect(meetingsView(answer({ error: "Google cavab vermədi" }), saved)).toEqual({ meetings: [standup], lost: { since: at(8, 15) } });
    expect(meetingsView(answer({ error: "Google cavab vermədi" }), null)).toEqual({ meetings: [], lost: { since: null } });
  });

  it("an error without any earlier sync means never connected: nothing", () => {
    expect(meetingsView(answer({ error: "Google Calendar qoşulmayıb.", lastSyncAt: null }), saved)).toEqual({ meetings: [], lost: null });
  });
});

describe("meetings in the grid", () => {
  it("share the width with a task's block at the same time", () => {
    const [m] = meetingBlocks([standup], day);
    const placed = layoutBlocks([{ plannedStart: at(10, 30), plannedEnd: at(11, 30) }, m!], 9);
    expect(placed.map((p) => `${p.column + 1}/${p.columns}`)).toEqual(["1/2", "2/2"]);
  });

  it("one over midnight is cut to today, but keeps its own times for showing", () => {
    const [night] = meetingBlocks([{ title: "Gecə", start: at(23, 0, 21), end: at(1) }], day);
    expect(gridHours([night!])).toEqual({ first: 0, last: 20 });
    expect(layoutBlocks([night!], 0)[0]).toMatchObject({ top: 0, height: 80 });
    expect(night!.meeting.start).toBe(at(23, 0, 21));
  });
});
