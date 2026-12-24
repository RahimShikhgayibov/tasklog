import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { renderToStaticMarkup } from "react-dom/server";
import { MemoryRouter } from "react-router";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { keys } from "../api/hooks";
import type { Area, UpcomingPlan } from "../api/types";
import { at, brokenStorage, fakeStorage } from "../lib/testTask";
import { readUpcomingOpen, saveUpcomingOpen } from "../lib/upcomingPlans";
import { UpcomingPlans } from "./UpcomingPlans";

const health: Area = { id: "a1", categoryId: "c1", name: "Sağlamlıq", color: "#db2777", icon: "heart", order: 0 };
const pill: UpcomingPlan = {
  planId: "p1", areaId: "a1", title: "Dərman", date: "2026-12-23", time: "12:00", durationMinutes: 5, kind: "Course", number: 12, length: 30,
};
const water: UpcomingPlan = { ...pill, planId: "p2", title: "Su", time: null, kind: "Routine", number: null, length: null };
const list = [pill, water, { ...pill, date: "2026-12-24", number: 13 }];

const section = (data: UpcomingPlan[] = list) => {
  const qc = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity } } });
  qc.setQueryData(keys.upcomingPlans, data);
  qc.setQueryData(keys.areas, [health]);
  return renderToStaticMarkup(
    <MemoryRouter>
      <QueryClientProvider client={qc}>
        <UpcomingPlans />
      </QueryClientProvider>
    </MemoryRouter>,
  );
};

beforeEach(() => {
  vi.stubGlobal("localStorage", fakeStorage());
  vi.useFakeTimers({ now: new Date(at(9)), toFake: ["Date"] });
});
afterEach(() => {
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

it("is folded at first: only how many there are", () => {
  const html = section();
  expect(html).toContain('aria-expanded="false"');
  expect(html).toContain("Planlardan · 3");
  expect(html).not.toContain("Dərman");
});

it("opened, it stays open on this device, and closed it stays closed", () => {
  saveUpcomingOpen(true);
  expect(localStorage.getItem("tasklog.upcomingPlansOpen")).toBe("1");
  expect(section()).toContain('aria-expanded="true"');
  saveUpcomingOpen(false);
  expect(section()).toContain('aria-expanded="false"');
});

it("open: by day, a row leads to its plan and has no checkbox", () => {
  saveUpcomingOpen(true);
  const html = section();
  expect([...html.matchAll(/<h2[^>]*>([^<]*)<\/h2>/g)].map((m) => m[1])).toEqual(["Sabah — 23 Dekabr", "Cümə axşamı — 24 Dekabr"]);
  expect(html.match(/href="\/areas\/a1\/plans\/p1"/g)).toHaveLength(2);
  expect(html).toContain("kurs · 12/30");
  expect(html).toContain("kurs · 13/30");
  expect(html).toMatch(/<span class="upcoming-time"><\/span>.*Su.*rutin/);
  expect(html).not.toContain("check");
});

it("without anything to come it is not there", () => {
  expect(section([])).toBe("");
});

it("without storage it is folded, and nothing breaks", () => {
  vi.stubGlobal("localStorage", brokenStorage);
  expect(readUpcomingOpen()).toBe(false);
  expect(() => saveUpcomingOpen(true)).not.toThrow();
});
