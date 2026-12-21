import type { Task, UpdateTaskInput } from "../api/types";

// Small pure helpers for editing tasks in the React Query cache.
// Kept here (not in hooks.ts) so they can be unit-tested.

/** The editable fields of a task, in the shape PUT /api/tasks/{id} expects. */
export function toUpdateInput(t: Task): UpdateTaskInput {
  return {
    title: t.title,
    description: t.description,
    priority: t.priority,
    dueAt: t.dueAt,
    categoryId: t.categoryId,
    tags: t.tags,
    recurrence: t.recurrence,
    kind: t.kind,
    estimateMinutes: t.estimateMinutes,
  };
}

/**
 * The full PUT body for a change to a few fields.
 *
 * PUT replaces every field, so `latest` must be the newest known version of
 * the task. Building it from an older copy would quietly undo an edit made a
 * moment earlier (e.g. the description saved on blur, then the priority
 * changed right after).
 */
export function buildUpdateInput(latest: Task, patch: Partial<UpdateTaskInput>): UpdateTaskInput {
  return { ...toUpdateInput(latest), ...patch };
}

/** true when the patch would not change anything (no request needed). */
export function isNoopPatch(latest: Task, patch: Partial<UpdateTaskInput>): boolean {
  return JSON.stringify(buildUpdateInput(latest, patch)) === JSON.stringify(toUpdateInput(latest));
}

/**
 * Applies `change` to the task with this id wherever it sits in a cached
 * value: a list of tasks, a single task, or neither (e.g. the sidebar counts,
 * which are returned unchanged).
 */
export function updateCachedTask(cached: unknown, id: string, change: (t: Task) => Task): unknown {
  if (Array.isArray(cached)) {
    const list = cached as Task[];
    return list.some((t) => t.id === id) ? list.map((t) => (t.id === id ? change(t) : t)) : cached;
  }
  if (cached && typeof cached === "object" && (cached as Task).id === id) {
    return change(cached as Task);
  }
  return cached;
}

/** Changes for optimistic updates. */
export const withPatch =
  (patch: Partial<UpdateTaskInput>) =>
  (t: Task): Task => ({ ...t, ...patch });

export const withCompleted =
  (isCompleted: boolean, nowIso: string) =>
  (t: Task): Task => ({ ...t, isCompleted, completedAt: isCompleted ? nowIso : null });

export const withSubTaskDone =
  (subId: string, isDone: boolean) =>
  (t: Task): Task => ({
    ...t,
    subTasks: t.subTasks.map((s) => (s.id === subId ? { ...s, isDone } : s)),
  });
