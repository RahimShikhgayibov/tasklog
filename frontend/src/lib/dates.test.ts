import { describe, expect, it } from "vitest";
import { todayPlanRange } from "./dates";

describe("todayPlanRange", () => {
  const now = new Date(2026, 11, 17, 9, 0); // local time
  const at = (day: number, h: number, m = 0) => new Date(2026, 11, day, h, m).toISOString();

  it("shows today's block in local time", () => {
    expect(todayPlanRange({ plannedStart: at(17, 10), plannedEnd: at(17, 11, 30) }, now)).toBe("10:00–11:30");
  });

  it("hides a block from another day and a missing one", () => {
    expect(todayPlanRange({ plannedStart: at(16, 10), plannedEnd: at(16, 11) }, now)).toBeNull();
    expect(todayPlanRange({ plannedStart: null, plannedEnd: null }, now)).toBeNull();
  });
});
