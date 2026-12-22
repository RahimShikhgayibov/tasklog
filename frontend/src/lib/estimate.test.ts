import { describe, expect, it } from "vitest";
import type { PlannerSettings } from "../api/types";
import { estimateChips } from "./estimate";
import { describeChange, plannedMinutes } from "./labels";

const settings: PlannerSettings = { focusStart: "10:00", focusEnd: "15:00", defaultMinutes: { deep: 90, quick: 30, normal: 45 } };

describe("the active length chip", () => {
  it("is the kind's default when no length is set", () => {
    expect(plannedMinutes({ kind: "Deep", estimateMinutes: null }, settings)).toBe(90);
    expect(plannedMinutes({ kind: "Quick", estimateMinutes: null }, settings)).toBe(30);
    expect(plannedMinutes({ kind: "Normal", estimateMinutes: null }, settings)).toBe(45);
  });

  it("is the task's own length when set", () => {
    expect(plannedMinutes({ kind: "Deep", estimateMinutes: 15 }, settings)).toBe(15);
    expect(estimateChips(15)).toEqual([15, 30, 45, 60, 90, 120]);
  });

  it("comes last, as an extra chip, when it is not one of the usual lengths", () => {
    expect(estimateChips(20)).toEqual([15, 30, 45, 60, 90, 120, 20]);
  });
});

it("the history names the lock in Azerbaijani", () => {
  expect(describeChange({ field: "IsPlanLocked", from: "False", to: "True" })).toEqual({ label: "Kilid", from: "açıq", to: "kilidli" });
});
