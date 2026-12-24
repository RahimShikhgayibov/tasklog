import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { renderToStaticMarkup } from "react-dom/server";
import { expect, it } from "vitest";
import type { Area, Task } from "../api/types";
import { planTaskArea } from "../lib/areas";
import { planMeta } from "../lib/plans";
import { testPlan } from "../lib/testPlan";
import { testTask } from "../lib/testTask";
import { TaskRow } from "./TaskRow";

const health: Area = { id: "a1", categoryId: "c1", name: "Sağlamlıq", color: "#db2777", icon: "heart", order: 0 };
const plans = [testPlan(), testPlan({ id: "p2", kind: "Routine", length: null })];

const row = (task: Task) =>
  renderToStaticMarkup(
    <QueryClientProvider client={new QueryClient()}>
      <TaskRow task={task} area={planTaskArea(task, [health], plans)} plan={planMeta(task, plans)} selected={false} onSelect={() => {}} onToggle={() => {}} />
    </QueryClientProvider>,
  );

it("a plan's task says which time it is, with its area's icon instead of the kind's", () => {
  const course = row(testTask("Dərman", { planId: "p1", planNumber: 11, categoryId: "c1", estimateMinutes: 5 }));
  expect(course).toContain('<span class="meta-item">kurs · 11/30</span>');
  expect(course).toMatch(/class="area-mark" style="--a:var\(--area-health\)[^>]*><svg width="14"/);
  expect(course).not.toContain("kind-quick");
  expect(row(testTask("Su", { planId: "p2", categoryId: "c1" }))).toContain('<span class="meta-item">rutin</span>');
});

it("an own task stays as it was, in an area's category too", () => {
  const own = row(testTask("Həkimə zəng", { categoryId: "c1" }));
  expect(own).toContain("kind-quick");
  expect(own).not.toContain("area-mark");
  expect(own).not.toMatch(/kurs|rutin/);
});
