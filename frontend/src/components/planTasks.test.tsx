import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { renderToStaticMarkup } from "react-dom/server";
import { MemoryRouter } from "react-router";
import { expect, it, vi } from "vitest";
import { keys } from "../api/hooks";
import type { Task } from "../api/types";
import { formatDue } from "../lib/dates";
import { PLAN_TASK_STAYS } from "../lib/plans";
import { at, testTask } from "../lib/testTask";
import { movable } from "../lib/today";
import { OverdueBar } from "./OverdueBar";
import { TaskDetail } from "./TaskDetail";

vi.mock("../lib/usePhone", () => ({ usePhone: () => false })); // it asks the window for its width

// A course's or a routine's task does not leave its day.
const pill = testTask("Dərman", { planId: "p1", planNumber: 3, dueAt: at(12, 0, 21) });
const call = testTask("Zəng", { dueAt: at(18, 0, 21) });

function render(node: React.ReactNode, ...tasks: Task[]) {
  const qc = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity } } });
  for (const t of tasks) qc.setQueryData(keys.task(t.id), t);
  return renderToStaticMarkup(
    <MemoryRouter>
      <QueryClientProvider client={qc}>{node}</QueryClientProvider>
    </MemoryRouter>,
  );
}
const detail = (t: Task) => render(<TaskDetail taskId={t.id} onClose={() => {}} />, t);
const bar = (tasks: Task[]) => render(<OverdueBar tasks={tasks} onMove={() => {}} onOpen={() => {}} />);

it("the details of a plan's task only show the date, and say why", () => {
  const html = detail(pill);
  expect(html).not.toContain("datetime-local");
  expect(html).not.toContain("Son tarixi sil");
  expect(html).toContain(formatDue(pill.dueAt!));
  expect(html).toContain(PLAN_TASK_STAYS.replaceAll('"', "&quot;"));
});

it("the date of another task can be changed as before", () => {
  const html = detail(call);
  expect(html).toContain('type="datetime-local"');
  expect(html).toContain("Son tarixi sil");
  expect(html).not.toContain("Buraxılanda");
});

it("\"Bu günə al\" and \"Sabaha\" are only for the tasks that may move", () => {
  expect(movable([pill, call])).toEqual([call]);
  expect(bar([pill, call])).toContain("Sabaha");
  const only = bar([pill]);
  expect(only).toContain("Dərman"); // still there to open
  expect(only).not.toContain("Sabaha");
  expect(only).not.toContain("Bu günə al");
});
