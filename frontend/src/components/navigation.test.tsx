import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactNode } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { MemoryRouter } from "react-router";
import { describe, expect, it, vi } from "vitest";
import { keys } from "../api/hooks";
import type { Area, TaskCounts } from "../api/types";
import { todayRange } from "../lib/dates";
import { Sidebar } from "./Sidebar";
import { TabBar } from "./TabBar";

vi.mock("../lib/usePhone", () => ({ usePhone: () => false })); // it asks the window for its width

const area = (id: string, categoryId: string, name: string, order: number): Area => ({ id, categoryId, name, color: "#DB2777", icon: "heart", order });
const counts: TaskCounts = { today: 4, overdue: 0, upcoming: 0, allOpen: 9, byCategory: { work: 3 }, todayByCategory: { health: { done: 1, total: 5 } } };

/** Only the text and the links, as [group heading, ...links]. */
function sidebarGroups(areas: Area[] | undefined): string[][] {
  const qc = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity } } });
  const { start, end } = todayRange();
  qc.setQueryData([...keys.counts, { todayStart: start.toISOString(), todayEnd: end.toISOString() }], counts);
  qc.setQueryData(keys.categories, [
    { id: "work", name: "İş", color: "#3451D1" },
    { id: "health", name: "Sağlamlıq", color: "#DB2777" },
    { id: "sport", name: "İdman", color: "#4D7C0F" },
  ]);
  if (areas) qc.setQueryData(keys.areas, areas);
  const html = render(
    <QueryClientProvider client={qc}>
      <Sidebar />
    </QueryClientProvider>,
    "/",
  );
  return html
    .split('<p class="nav-heading">')
    .slice(1)
    .map((group) => [group.split("<")[0]!, ...[...group.matchAll(/<a [^>]*>(.*?)<\/a>/g)].map((m) => m[1]!.replace(/<[^>]+>/g, " ").trim().replace(/\s+/g, " "))]);
}

const render = (node: ReactNode, path: string) => renderToStaticMarkup(<MemoryRouter initialEntries={[path]}>{node}</MemoryRouter>);

describe("the sidebar", () => {
  it("areas come first with today's done/total, and are not among the categories", () => {
    expect(sidebarGroups([area("a1", "health", "Sağlamlıq", 1), area("a2", "sport", "İdman", 2)])).toEqual([
      ["SAHƏLƏR", "Sağlamlıq 1/5", "İdman"], // nothing today: no number
      ["KATEQORİYALAR", "İş 3"],
      ["JURNAL", "Tarixçə və jurnal", "Statistika"],
    ]);
  });

  it("the categories wait until the areas are known", () => {
    expect(sidebarGroups(undefined)[1]).toEqual(["KATEQORİYALAR"]);
    expect(sidebarGroups([])[1]).toEqual(["KATEQORİYALAR", "İş 3", "Sağlamlıq 0", "İdman 0"]);
  });
});

describe("the tab bar", () => {
  const tabs = (path: string) =>
    [...render(<TabBar />, path).matchAll(/<a ([^>]*)>.*?<\/svg>(.*?)<\/a>/g)].map((m) => ({
      label: m[2],
      to: /href="([^"]*)"/.exec(m[1]!)?.[1],
      active: m[1]!.includes('class="tab active"'),
    }));

  it("has five tabs in this order", () => {
    expect(tabs("/").map((t) => [t.label, t.to])).toEqual([
      ["Bu gün", "/"],
      ["Gələcək", "/upcoming"],
      ["Sahələr", "/areas"],
      ["Hamısı", "/all"],
      ["Jurnal", "/log"],
    ]);
  });

  it.each([
    ["/", ["Bu gün"]],
    ["/areas", ["Sahələr"]],
    ["/areas/x", ["Sahələr"]],
    ["/stats", []],
  ])("on %s the active one is %j", (path, active) => {
    expect(tabs(path).filter((t) => t.active).map((t) => t.label)).toEqual(active);
  });
});
