import type { Plan } from "../api/types";

/** A daily course of 30 at 12:00 that starts on Tuesday 22 December 2026. For tests only. */
export const testPlan = (over: Partial<Plan> = {}): Plan => ({
  id: "p1",
  areaId: "a1",
  title: "Dərman kursu",
  kind: "Course",
  schedule: "Daily",
  weekdays: null,
  intervalDays: null,
  timeMode: "Fixed",
  fixedTime: "12:00",
  durationMinutes: 5,
  length: 30,
  startDate: "2026-12-22",
  onMiss: "Skip",
  status: "Active",
  finishedAt: null,
  stats: { done: 0, missed: 0, remaining: 30, endDate: "2027-01-20", streak: null, nextDate: null },
  strip: ["today", ...Array<"upcoming">(29).fill("upcoming")],
  last14: null,
  todayTaskId: null,
  ...over,
});
