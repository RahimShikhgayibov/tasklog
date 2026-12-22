import { afterEach, describe, expect, it, vi } from "vitest";
import { hidePlanEmpty, isPlanEmptyHidden, readTodayView, saveTodayView } from "./todayView";

const fakeStorage = () => {
  const data = new Map<string, string>();
  return { getItem: (k: string) => data.get(k) ?? null, setItem: (k: string, v: string) => void data.set(k, v) };
};
const brokenStorage = {
  getItem: () => {
    throw new Error("SecurityError");
  },
  setItem: () => {
    throw new Error("QuotaExceededError");
  },
};

afterEach(() => vi.unstubAllGlobals());

describe("the view of Bu gün", () => {
  it("is the plan until something else is chosen, and is remembered", () => {
    vi.stubGlobal("localStorage", fakeStorage());
    expect(readTodayView()).toBe("plan");
    saveTodayView("list");
    expect(readTodayView()).toBe("list");
    expect(localStorage.getItem("tasklog.todayView")).toBe("list");
    saveTodayView("plan");
    expect(readTodayView()).toBe("plan");
  });

  it.each([
    ["missing", undefined],
    ["blocked", brokenStorage],
  ])("is the plan when storage is %s", (_, storage) => {
    vi.stubGlobal("localStorage", storage);
    expect(() => saveTodayView("list")).not.toThrow();
    expect(readTodayView()).toBe("plan");
  });
});

describe("Özüm qururam", () => {
  it("hides the empty state for that day only", () => {
    vi.stubGlobal("sessionStorage", fakeStorage());
    expect(isPlanEmptyHidden("2026-12-22")).toBe(false);
    hidePlanEmpty("2026-12-22");
    expect(isPlanEmptyHidden("2026-12-22")).toBe(true);
    expect(isPlanEmptyHidden("2026-12-23")).toBe(false);
  });

  it("does not fail without storage", () => {
    vi.stubGlobal("sessionStorage", brokenStorage);
    expect(() => hidePlanEmpty("2026-12-22")).not.toThrow();
    expect(isPlanEmptyHidden("2026-12-22")).toBe(false);
  });
});
