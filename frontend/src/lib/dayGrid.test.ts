import { describe, expect, it } from "vitest";
import { blockLook, gridHours, layoutBlocks } from "./dayGrid";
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
