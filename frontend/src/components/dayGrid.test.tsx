import { MutationObserver, QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { isValidElement, type ReactElement, type ReactNode } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { Area, Task } from "../api/types";
import { areaTone, planTaskArea } from "../lib/areas";
import type { MeetingBlock } from "../lib/meetings";
import { at, testTask } from "../lib/testTask";
import type { PlanDrag } from "../lib/usePlanDrag";
import { DayGrid } from "./DayGrid";
import { PlanChip } from "./PlanChip";
import { PlanLegend } from "./PlanLegend";

const screen = vi.hoisted(() => ({ phone: false }));
vi.mock("../lib/usePhone", () => ({ usePhone: () => screen.phone }));
const server = vi.hoisted(() => ({ complete: vi.fn(), reopen: vi.fn() }));
vi.mock("../api/client", () => ({ api: { tasks: server, planner: { settings: () => new Promise(() => {}) } } }));

const { keys, taskWriteOptions } = await import("../api/hooks");

const health: Area = { id: "a1", categoryId: "c1", name: "Sağlamlıq", color: "#db2777", icon: "heart", order: 0 };
const sport: Area = { id: "a2", categoryId: "c2", name: "İdman", color: "#4d7c0f", icon: "pulse", order: 1 };

const block = (id: string, from: [number, number], to: [number, number], over: Partial<Task> = {}) =>
  testTask(id, { plannedStart: at(...from), plannedEnd: at(...to), ...over });
const ofHealth = { planId: "p1", categoryId: "c1" };
const pill = block("Dərman", [12, 0], [12, 5], ofHealth);
const training = block("Məşq", [18, 0], [18, 30], { planId: "p2", categoryId: "c2", isPlanLocked: true });

const drag: PlanDrag = { gridRef: { current: null }, movingId: null, target: null, grab: () => {} };
const grid = (planned: Task[], meetings: MeetingBlock[] = []) =>
  renderToStaticMarkup(
    <QueryClientProvider client={new QueryClient()}>
      <DayGrid
        planned={planned}
        meetings={meetings}
        meetingsOld={false}
        categoryById={new Map()}
        areaOf={(t) => planTaskArea(t, [health, sport], [])}
        selectedId={null}
        onSelect={() => {}}
        onToggle={() => {}}
        drag={drag}
        canDrag
      />
    </QueryClientProvider>,
  );
/** The class and the style of the block or chip that has this text. */
const boxOf = (html: string, title: string) => {
  const box = html.split(/(?=<(?:button|div)[^>]* class="plan-(?:block|chip)[ "])/).slice(1).find((part) => part.includes(title))!;
  const [, classes, style] = /class="([^"]*)" style="([^"]*)"/.exec(box)!;
  return { classes: classes!, style: style! };
};

beforeEach(() => {
  screen.phone = false;
  vi.useFakeTimers({ now: new Date(at(14)), toFake: ["Date"] });
});
afterEach(() => vi.useRealTimers());

describe("a plan's task in the grid", () => {
  it("of 5 or 10 minutes is a chip, of 15 a block in its area's colors", () => {
    const html = grid([pill, block("On", [13, 0], [13, 10], ofHealth), block("On beş", [15, 0], [15, 15], ofHealth), training]);
    expect(html.match(/class="plan-chip"/g)).toHaveLength(2);
    expect(boxOf(html, "Dərman").classes).toBe("plan-chip");
    expect(boxOf(html, "On beş").classes).toBe("plan-block area short");
    expect(boxOf(html, "Məşq").style).toContain("--a:var(--area-sport)");
    expect(boxOf(html, "Dərman").style).toContain("--a:var(--area-health)");
  });

  it("an own task keeps its kind's look, however short", () => {
    expect(boxOf(grid([block("Zəng", [10, 0], [10, 5])]), "Zəng").classes).toBe("plan-block quick short");
  });

  it("a completed block looks like any completed block", () => {
    const html = grid([{ ...training, isCompleted: true }]);
    expect(boxOf(html, "Məşq").classes).toBe("plan-block done");
  });

  it("leaves room for the chip only beside it, a meeting too", () => {
    const meeting = { title: "Görüş", start: at(11, 30), end: at(12, 30) };
    const html = grid([pill, training], [{ id: "m1", title: meeting.title, meeting, plannedStart: meeting.start, plannedEnd: meeting.end }]);
    expect(boxOf(html, "Görüş").style).toContain("--chip-room");
    expect(boxOf(html, "Məşq").style).not.toContain("--chip-room");
    expect(boxOf(html, "Məşq").style).toContain("width:calc(100% - 0px)");
  });

  it("the chip's time is only for screen readers on a phone", () => {
    expect(grid([pill])).toContain('<span class="plan-chip-time">12:00</span>');
    screen.phone = true;
    expect(grid([pill])).toContain('<span class="sr-only">12:00</span>');
  });
});

describe("the phone's morning", () => {
  const early = [block("Vitamin", [8, 0], [8, 5], { ...ofHealth, isCompleted: true }), block("Qaçış", [7, 0], [7, 30])];

  it("is one line after 09:00, and the grid begins at 9", () => {
    screen.phone = true;
    const html = grid([...early, pill]);
    expect(html).toContain("07:00–09:00 · 2 iş, 1-i edildi");
    expect(html).not.toContain("Vitamin");
    expect(html).not.toContain("Qaçış");
    expect(html).not.toContain("<span>08:00</span>");
    expect(html).toContain("Dərman");
  });

  it("is in the grid before 09:00, and always on desktop", () => {
    expect(grid(early)).toContain("Qaçış");
    expect(grid(early)).not.toContain("morning-pill");
    screen.phone = true;
    vi.setSystemTime(new Date(at(8, 59)));
    expect(grid(early)).toContain("<span>07:00</span>");
    expect(grid(early)).not.toContain("morning-pill");
  });

  it("without early tasks there is no line", () => {
    screen.phone = true;
    expect(grid([pill])).not.toContain("morning-pill");
  });
});

describe("PlanLegend", () => {
  const legend = (...tasks: Task[]) =>
    renderToStaticMarkup(<PlanLegend tasks={tasks} areaOf={(t) => planTaskArea(t, [health, sport], [])} />);

  it("only on a day with plan tasks", () => {
    expect(legend(testTask("a"))).toBe("");
    expect(legend(testTask("a"), pill)).toMatch(/Öz işlərin.*Planlardan \(sahələr\)/);
  });

  it("in the color of the area with the most of them", () => {
    expect(legend(pill, training)).toContain("--a-tint:var(--area-health-tint)");
    expect(legend(pill, training, { ...training, id: "b" })).toContain("--a-tint:var(--area-sport-tint)");
  });
});

describe("the chip's checkbox", () => {
  const buttons = (node: ReactNode): ReactElement<{ className: string; onClick: () => void; children?: ReactNode }>[] =>
    Array.isArray(node)
      ? node.flatMap(buttons)
      : isValidElement<{ className: string; onClick: () => void; children?: ReactNode }>(node)
        ? [...(node.type === "button" ? [node] : []), ...buttons(node.props.children)]
        : [];

  it("completes at once, before the server answers; the rest of the chip only opens the details", async () => {
    server.complete.mockReturnValue(new Promise(() => {}));
    const qc = new QueryClient();
    const list = keys.taskList({ status: "open" });
    qc.setQueryData(list, [pill]);
    const complete = new MutationObserver(qc, taskWriteOptions(qc).complete);
    const onSelect = vi.fn();
    const chip = PlanChip({
      task: pill, top: 0, area: health, tone: areaTone(health.color), selected: false, phone: false, onSelect,
      onToggle: () => void complete.mutate(pill.id),
    });
    const [main, check] = buttons(chip);

    main!.props.onClick();
    expect(onSelect).toHaveBeenCalledOnce();
    expect(server.complete).not.toHaveBeenCalled();

    check!.props.onClick();
    await vi.waitFor(() => expect(server.complete).toHaveBeenCalledWith(pill.id));
    expect(onSelect).toHaveBeenCalledOnce();
    const [now] = qc.getQueryData<Task[]>(list)!;
    expect(now!.isCompleted).toBe(true);
    expect(boxOf(grid([now!]), "Dərman").classes).toBe("plan-chip done");
  });
});
