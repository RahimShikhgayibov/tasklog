import type { CalendarEvents, Meeting } from "../api/types";
import { fromDateKey } from "./dates";

// The user's Google meetings in the day grid. The server never stores them;
// this device keeps today's last good answer, to show while Google cannot be
// read. Logging out deletes it (see clearMeetings).

const PREFIX = "tasklog.meetings.";

export interface SavedMeetings {
  /** When they were read, ISO. */
  savedAt: string;
  events: Meeting[];
}

/** Keeps the day's meetings (yyyy-MM-dd) and drops every other day's. */
export function saveMeetings(day: string, saved: SavedMeetings) {
  try {
    removeKeys((key) => key !== PREFIX + day);
    localStorage.setItem(PREFIX + day, JSON.stringify(saved));
  } catch {
    // Not kept; there will be nothing to show if Google fails.
  }
}

export function readMeetings(day: string): SavedMeetings | null {
  try {
    const saved = JSON.parse(localStorage.getItem(PREFIX + day) ?? "null") as SavedMeetings | null;
    return saved && Array.isArray(saved.events) && !Number.isNaN(Date.parse(saved.savedAt)) ? saved : null;
  } catch {
    return null;
  }
}

export function clearMeetings() {
  try {
    removeKeys(() => true);
  } catch {
    // Storage is switched off: nothing was kept.
  }
}

function removeKeys(which: (key: string) => boolean) {
  const keys = Array.from({ length: localStorage.length }, (_, i) => localStorage.key(i) ?? "");
  for (const key of keys) if (key.startsWith(PREFIX) && which(key)) localStorage.removeItem(key);
}

export interface MeetingsView {
  meetings: Meeting[];
  /** Google cannot be read: the meetings, if any, are the last ones read at `since`. */
  lost: { since: string | null } | null;
}

/**
 * What the grid shows. `answer`: null = no Google Calendar on this server
 * (404), undefined = not loaded. An error counts only when Google has been
 * read before (lastSyncAt); otherwise the calendar was simply never connected.
 */
export function meetingsView(answer: CalendarEvents | null | undefined, saved: SavedMeetings | null): MeetingsView {
  if (!answer) return { meetings: [], lost: null };
  if (!answer.error) return { meetings: answer.events, lost: null };
  if (!answer.lastSyncAt) return { meetings: [], lost: null };
  return { meetings: saved?.events ?? [], lost: { since: saved?.savedAt ?? null } };
}

/** A meeting as the grid lays it out: like a task's block, cut to the day. */
export interface MeetingBlock {
  id: string;
  title: string;
  plannedStart: string;
  plannedEnd: string;
  meeting: Meeting;
}

export function meetingBlocks(meetings: Meeting[], day: string): MeetingBlock[] {
  const midnight = fromDateKey(day);
  // An end after midnight is the grid's own business (it stops at 24:00).
  return meetings.map((m, i) => ({
    id: `meeting-${i}-${m.start}`,
    title: m.title,
    plannedStart: new Date(m.start) < midnight ? midnight.toISOString() : m.start,
    plannedEnd: m.end,
    meeting: m,
  }));
}
