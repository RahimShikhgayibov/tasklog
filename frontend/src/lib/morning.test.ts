import { describe, expect, it } from "vitest";
import { morningText, splitMorning } from "./morning";
import { at, testTask } from "./testTask";

const block = (id: string, from: [number, number], to: [number, number], isCompleted = false) =>
  testTask(id, { plannedStart: at(...from), plannedEnd: at(...to), isCompleted });
const a = block("a", [7, 30], [7, 35], true);
const b = block("b", [8, 0], [8, 30]);
const c = block("c", [8, 45], [9, 0]);

describe("splitMorning", () => {
  const ids = (now: Date) => {
    const { morning, rest } = splitMorning([a, b, c, block("over", [8, 45], [9, 15]), block("late", [9, 0], [9, 5])], now);
    return [morning.map((t) => t.id), rest.map((t) => t.id)];
  };

  it("from 09:00 on: what ended by 09:00", () => {
    expect(ids(new Date(at(9)))).toEqual([["a", "b", "c"], ["over", "late"]]);
    expect(ids(new Date(at(20)))).toEqual([["a", "b", "c"], ["over", "late"]]);
  });

  it("nothing before 09:00", () => {
    expect(ids(new Date(at(8, 59)))).toEqual([[], ["a", "b", "c", "over", "late"]]);
  });
});

describe("morningText", () => {
  const done = (...tasks: ReturnType<typeof block>[]) => tasks.map((t) => ({ ...t, isCompleted: true }));

  it("from the first hour, with how many are done", () => {
    expect(morningText([a, b, c], [])).toBe("07:00–09:00 · 3 iş, 1-i edildi");
    expect(morningText(done(a, b, c), [])).toBe("07:00–09:00 · 3-ü edildi");
    expect(morningText([b], [])).toBe("08:00–09:00 · 1 iş, 0-ı edildi");
  });

  it("names the hidden meetings too", () => {
    const standUp = { plannedStart: at(8, 30), plannedEnd: at(8, 45) };
    expect(morningText(done(a, b), [standUp])).toBe("07:00–09:00 · 2-si edildi · 1 görüş");
    expect(morningText([], [standUp])).toBe("08:00–09:00 · 1 görüş");
  });
});
