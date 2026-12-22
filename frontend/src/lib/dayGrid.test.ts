import { describe, expect, it } from "vitest";
import {
  blockLength,
  blockLook,
  dropLabel,
  dropTarget,
  dropTimes,
  edgeScroll,
  gridHours,
  layoutBlocks,
  px,
  startAt,
} from "./dayGrid";
import { at, testTask } from "./testTask";

const block = (id: string, from: [number, number], to: [number, number]) =>
  testTask(id, { plannedStart: at(...from), plannedEnd: at(...to) });
const columns = (tasks: ReturnType<typeof block>[]) =>
  layoutBlocks(tasks, 9).map((b) => `${b.task.id} ${b.column + 1}/${b.columns}`);

describe("gridHours", () => {
  it("is 9–20 with no blocks or blocks inside it", () => {
    expect(gridHours([])).toEqual({ first: 9, last: 20 });
    expect(gridHours([block("a", [9, 0], [20, 0])])).toEqual({ first: 9, last: 20 });
  });

  it("grows to whole hours for a block outside", () => {
    expect(gridHours([block("a", [7, 45], [8, 15]), block("b", [19, 30], [20, 30])])).toEqual({ first: 7, last: 21 });
  });

  it("stops at midnight for a block that runs over it", () => {
    const late = testTask("a", { plannedStart: at(23, 30), plannedEnd: at(0, 30, 23) });
    expect(gridHours([late]).last).toBe(24);
  });
});

describe("layoutBlocks", () => {
  it("80px an hour, from the first hour", () => {
    const [b] = layoutBlocks([block("a", [10, 0], [11, 30])], 9);
    expect(b).toMatchObject({ top: 80, height: 120, column: 0, columns: 1 });
    expect(layoutBlocks([block("a", [15, 15], [15, 30])], 9)[0]).toMatchObject({ top: 500, height: 20 });
  });

  it("a block shorter than 15 minutes is still tall enough to read", () => {
    expect(layoutBlocks([block("a", [10, 0], [10, 5])], 9)[0]!.height).toBe(20);
  });

  it("blocks one after another keep the full width", () => {
    expect(columns([block("b", [11, 30], [12, 0]), block("a", [10, 0], [11, 30])])).toEqual(["a 1/1", "b 1/1"]);
  });

  it("overlapping blocks stand side by side", () => {
    expect(columns([block("a", [10, 0], [11, 30]), block("b", [11, 0], [12, 0]), block("c", [15, 0], [15, 30])])).toEqual([
      "a 1/2",
      "b 2/2",
      "c 1/1",
    ]);
  });

  it("a column is used again, and the whole group shares the width", () => {
    // a runs through b and c; c starts after b has ended.
    expect(columns([block("a", [10, 0], [13, 0]), block("b", [10, 30], [11, 0]), block("c", [11, 30], [12, 0])])).toEqual([
      "a 1/2",
      "b 2/2",
      "c 2/2",
    ]);
    expect(columns([block("a", [10, 0], [12, 0]), block("b", [10, 0], [11, 0]), block("c", [10, 30], [11, 0])])).toEqual([
      "a 1/3",
      "b 2/3",
      "c 3/3",
    ]);
  });
});

it("blockLook: by kind, and an Adi task by the category Şəxsi", () => {
  const personal = { id: "c", name: "Şəxsi", color: "#000" };
  expect(blockLook(testTask("a", { kind: "Deep" }), personal)).toBe("focus");
  expect(blockLook(testTask("a", { kind: "Quick" }), personal)).toBe("quick");
  expect(blockLook(testTask("a", { kind: "Normal" }), personal)).toBe("personal");
  expect(blockLook(testTask("a", { kind: "Normal" }), { ...personal, name: "İş" })).toBe("plain");
  expect(blockLook(testTask("a", { kind: "Normal" }))).toBe("plain");
});

describe("dragging", () => {
  const hours = { first: 9, last: 20 };

  it("the top edge becomes a time on a five-minute step, and back", () => {
    expect(startAt(0, 30, hours)).toBe(9 * 60);
    expect(startAt(86, 30, hours)).toBe(10 * 60 + 5); // 64.5 minutes below 09:00
    expect(startAt(83, 30, hours)).toBe(10 * 60); // 62.25
    for (let m = 9 * 60; m <= 19 * 60; m += 5) expect(startAt(px(m - 9 * 60), 30, hours)).toBe(m);
  });

  it("the grid shows 7–23 while dragging, more when a block lies outside, and is back to 9–20 afterwards", () => {
    const usual = [block("a", [10, 0], [11, 0])];
    expect(gridHours(usual, true)).toEqual({ first: 7, last: 23 });
    expect(gridHours([block("a", [6, 30], [7, 0]), block("b", [23, 0], [23, 30])], true)).toEqual({ first: 6, last: 24 });
    expect(gridHours(usual)).toEqual(hours);
    // A block dropped at 21:00 stays in view.
    expect(gridHours([block("a", [21, 0], [22, 0])])).toEqual({ first: 9, last: 22 });
  });

  it("the whole range can be reached while dragging", () => {
    const wide = gridHours([], true);
    expect(startAt(0, 60, wide)).toBe(7 * 60);
    expect(startAt(px(14 * 60), 60, wide)).toBe(21 * 60);
    expect(startAt(5000, 60, wide)).toBe(22 * 60);
  });

  it("the block stays inside the hours shown", () => {
    expect(startAt(-200, 30, hours)).toBe(9 * 60);
    expect(startAt(5000, 90, hours)).toBe(18 * 60 + 30);
  });

  it("the length goes up to a whole step, within what the server takes", () => {
    expect([1, 5, 37, 90, 480, 900].map(blockLength)).toEqual([5, 5, 40, 90, 480, 480]);
  });

  it("only a real overlap with a meeting counts, not touching it", () => {
    const meetings = [block("m", [11, 0], [12, 0])];
    const over = (h: number, m: number) => dropTarget(h * 60 + m, 60, meetings).overMeeting;
    expect([over(10, 0), over(10, 5), over(11, 30), over(11, 55), over(12, 0)]).toEqual([false, true, true, true, false]);
    expect(dropTarget(600, 180, meetings).overMeeting).toBe(true); // around it
    expect(dropTarget(660, 60, []).overMeeting).toBe(false);
  });

  it("the label has the times, and the warning over a meeting", () => {
    expect(dropLabel({ start: 605, end: 695, overMeeting: false })).toBe("10:05–11:35");
    expect(dropLabel({ start: 605, end: 695, overMeeting: true })).toBe("10:05–11:35 · Görüşlə üst-üstə düşür");
    expect(dropLabel({ start: 1410, end: 1440, overMeeting: false })).toBe("23:30–00:00");
  });

  it("the server gets the times of the local day", () => {
    expect(dropTimes({ start: 605, end: 695, overMeeting: false }, new Date(at(15)))).toEqual({ start: at(10, 5), end: at(11, 35) });
  });

  it("the grid scrolls faster the nearer the pointer is to its edge", () => {
    expect(edgeScroll(300, 100, 600)).toBe(0);
    expect(edgeScroll(130, 100, 600)).toBeLessThan(0);
    expect(edgeScroll(105, 100, 600)).toBeLessThan(edgeScroll(130, 100, 600));
    expect(edgeScroll(590, 100, 600)).toBeGreaterThan(0);
  });
});
