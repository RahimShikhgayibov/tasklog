import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { renderToStaticMarkup } from "react-dom/server";
import { MemoryRouter } from "react-router";
import { expect, it } from "vitest";
import type { Plan } from "../api/types";
import { testPlan } from "../lib/testPlan";
import { PlanCard } from "./PlanCard";
import { Routines } from "./Routines";

const render = (node: React.ReactNode) =>
  renderToStaticMarkup(
    <MemoryRouter>
      <QueryClientProvider client={new QueryClient()}>{node}</QueryClientProvider>
    </MemoryRouter>,
  );
const classes = (html: string) => [...html.matchAll(/class="cell (\w+)"/g)].map((m) => m[1]);
const text = (html: string) => html.replace(/<[^>]+>/g, "|").replace(/\|+/g, "|");
const stats = { done: 1, missed: 1, remaining: 2, endDate: "2026-12-25", streak: null, nextDate: null };
const course = testPlan({ length: 4, stats, strip: ["done", "missed", "today", "upcoming"] });

it("a course's card: a square for each time, the menu, what was missed", () => {
  const html = render(<PlanCard plan={course} />);
  expect(classes(html)).toEqual(["done", "missed", "today", "upcoming"]);
  expect(html).toContain('href="/areas/a1/plans/p1"');
  expect(text(html)).toContain("|Fasilə ver|Redaktə|Planı bitir|Sil|");
  expect(text(html)).toContain("|1 buraxılıb|");
});

it("a paused one can go on; a finished one has only \"Sil\"", () => {
  const paused = text(render(<PlanCard plan={{ ...course, status: "Paused" }} />));
  expect(paused).toContain("|Fasilədə|");
  expect(paused).toContain("|Davam et|Redaktə|");
  const finished = render(<PlanCard plan={{ ...course, status: "Finished" }} />);
  expect(finished).not.toContain("Plan menyusu");
  expect(text(finished)).toContain("|Sil|");
});

it("a routine's row: 14 days and the streak; no routines, no card", () => {
  const last14: Plan["last14"] = [...Array<"off">(11).fill("off"), "missed", "done", "done"];
  const html = render(<Routines routines={[testPlan({ kind: "Routine", length: null, strip: null, last14, stats: { ...stats, streak: 2 } })]} />);
  expect(classes(html)).toEqual(last14);
  expect(text(html)).toContain("|Hər gün 12:00 · 5 dəq · bu gün edildi|");
  expect(text(html)).toContain("| 2 gün|");
  expect(render(<Routines routines={[]} />)).toBe("");
});
