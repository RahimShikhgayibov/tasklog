import { describe, expect, it } from "vitest";
import shared from "../../../shared/quick-add-cases.json";
import type { Category, Priority, Recurrence, TaskKind } from "../api/types";
import { parseQuickAdd, type QuickAddResult } from "./quickAdd";

// The same cases are checked against the server's parser (QuickAddParserTests
// in the backend), so the two parsers cannot drift apart. Add new cases there.
interface SharedCase {
  name: string;
  input: string;
  expected: {
    title: string;
    tags: string[];
    priority?: string;
    category?: string;
    dueAt?: string;
    recurrence?: string;
    kind?: string;
    estimateMinutes?: number;
  };
}

const categories: Category[] = shared.categories;

// Times in the file have no zone, so new Date() reads them as local time,
// which is what parseQuickAdd works in.
const now = new Date(shared.now);

describe("parseQuickAdd (shared/quick-add-cases.json)", () => {
  it.each((shared.cases as SharedCase[]).map((c) => [c.name, c] as const))("%s", (_name, c) => {
    const e = c.expected;
    const expected: QuickAddResult = { title: e.title, tags: e.tags };
    if (e.priority) expected.priority = e.priority as Priority;
    if (e.category) expected.categoryId = categories.find((x) => x.name === e.category)!.id;
    if (e.dueAt) expected.dueAt = new Date(e.dueAt);
    if (e.recurrence) expected.recurrence = e.recurrence as Recurrence;
    if (e.kind) expected.kind = e.kind as TaskKind;
    if (e.estimateMinutes) expected.estimateMinutes = e.estimateMinutes;

    expect(parseQuickAdd(c.input, categories, now)).toEqual(expected);
  });
});
