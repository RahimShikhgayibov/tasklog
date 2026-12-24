import {
  mutationOptions,
  useInfiniteQuery,
  useIsMutating,
  useMutation,
  useQuery,
  useQueryClient,
  type QueryClient,
  type QueryKey,
} from "@tanstack/react-query";
import { todayRange } from "../lib/dates";
import { updateCachedPlans, withAreaDone } from "../lib/plans";
import { buildUpdateInput, updateCachedTask, withCompleted, withPatch, withSubTaskDone } from "../lib/taskCache";
import { dueInTodaysPlan } from "../lib/today";
import { api, type TaskQuery } from "./client";
import type { ActivityAction, Area, CreateAreaInput, CreateTaskInput, Plan, PlannerSettings, SaveJournalInput, SavePlanInput, Task, TaskCounts, UpdateTaskInput } from "./types";

export const keys = {
  auth: ["auth"] as const,
  tasks: ["tasks"] as const,
  taskList: (q: TaskQuery) => ["tasks", "list", q] as const,
  task: (id: string) => ["tasks", "one", id] as const,
  counts: ["tasks", "counts"] as const,
  categories: ["categories"] as const,
  areas: ["areas"] as const,
  plans: ["plans"] as const,
  /** One area's, or everybody's. */
  planList: (areaId = "all") => ["plans", areaId] as const,
  plan: (id: string) => ["plans", "one", id] as const,
  /** Under "plans": loaded again after every change of a plan. */
  upcomingPlans: ["plans", "upcoming"] as const,
  activity: ["activity"] as const,
  journal: ["journal"] as const,
  stats: ["stats"] as const,
  plannerSettings: ["planner-settings"] as const,
  calendarEvents: (date: string) => ["calendar", "events", date] as const,
};

// What a change can affect, i.e. what to load again afterwards.
// A task change never touches the category list or the journal entries, so
// those are left alone (the category list is always on screen in the sidebar:
// refreshing it cost one extra request per click).
const AFTER_TASK_CHANGE: readonly QueryKey[] = [keys.tasks, keys.plans, keys.activity, keys.stats];
const AFTER_PLAN_CHANGE: readonly QueryKey[] = [...AFTER_TASK_CHANGE, keys.areas];
const AFTER_CATEGORY_CHANGE: readonly QueryKey[] = [keys.categories, keys.areas, keys.tasks, keys.activity, keys.stats];
const AFTER_AREA_CHANGE: readonly QueryKey[] = [keys.areas, keys.categories, keys.counts];

const refresh = (qc: QueryClient, groups: readonly QueryKey[]) =>
  Promise.all(groups.map((queryKey) => qc.invalidateQueries({ queryKey })));

/**
 * All task writes share one queue (TanStack Query "scope"): they reach the
 * server one by one, in the order they were made. On the slow free server a
 * quick second edit could otherwise arrive before the first one finished.
 */
const TASK_WRITE = { mutationKey: ["task-write"], scope: { id: "task-write" } };

/**
 * Load fresh data only after the last write in the queue. A refresh in the
 * middle would briefly show the old state of changes still waiting their turn.
 * (While its onSettled runs, a mutation still counts as running, hence 1.)
 */
const isLastTaskWrite = (qc: QueryClient) => qc.isMutating({ mutationKey: TASK_WRITE.mutationKey }) <= 1;

/** A task write is on its way or waiting. */
export const hasTaskWrites = (qc: QueryClient) => qc.isMutating({ mutationKey: TASK_WRITE.mutationKey }) > 0;

/** How many of them. */
export const useTaskWriteCount = () => useIsMutating({ mutationKey: TASK_WRITE.mutationKey });

type Snapshot = Array<[QueryKey, unknown]>;

/**
 * Optimistic update: shows a change in every cached copy of the task at once,
 * before the server answers. Returns the old data, to put back on an error.
 */
async function showNow(qc: QueryClient, id: string, change: (t: Task) => Task): Promise<Snapshot> {
  // A refetch already on its way would overwrite the change with old data.
  await qc.cancelQueries({ queryKey: keys.tasks });
  const snapshot = qc.getQueriesData<unknown>({ queryKey: keys.tasks });
  qc.setQueriesData<unknown>({ queryKey: keys.tasks }, (old: unknown) => updateCachedTask(old, id, change));
  return snapshot;
}

/** Completing or reopening also changes the task's plan and its area's count. */
async function showDone(qc: QueryClient, id: string, isDone: boolean): Promise<Snapshot> {
  await qc.cancelQueries({ queryKey: keys.plans });
  const plans = qc.getQueriesData<unknown>({ queryKey: keys.plans });
  const tasks = await showNow(qc, id, withCompleted(isDone, new Date().toISOString()));
  const before = tasks.flatMap(([, data]) => (Array.isArray(data) ? (data as Task[]) : [])).find((t) => t.id === id);
  if (before) qc.setQueriesData<TaskCounts>({ queryKey: keys.counts }, (old) => old && withAreaDone(old, before, isDone));
  qc.setQueriesData<unknown>({ queryKey: keys.plans }, (old: unknown) => updateCachedPlans(old, id, isDone));
  return [...tasks, ...plans];
}

function putBack(qc: QueryClient, snapshot: Snapshot | undefined) {
  snapshot?.forEach(([queryKey, data]) => qc.setQueryData(queryKey, data));
}

export const useAuth = () =>
  useQuery({ queryKey: keys.auth, queryFn: api.auth.me, staleTime: Infinity, retry: 2 });

export function useLogin() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (password: string) => api.auth.login(password),
    onSuccess: () => {
      qc.setQueryData(keys.auth, true);
      // Anything that failed with 401 before the login loads again.
      qc.invalidateQueries({ predicate: (q) => q.queryKey[0] !== keys.auth[0] });
    },
  });
}

export function useLogout() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: api.auth.logout,
    onSettled: async () => {
      // An /auth/me still on its way (the server was waking up) must not log in again.
      await qc.cancelQueries({ queryKey: keys.auth });
      // The app then drops everything it knows of the user: see forgetUser.
      qc.setQueryData(keys.auth, false);
    },
  });
}

export const useTasks = (q: TaskQuery, enabled = true) =>
  useQuery({ queryKey: keys.taskList(q), queryFn: () => api.tasks.list(q), enabled });

export function useTaskCounts(now: Date) {
  const { start, end } = todayRange(now);
  const day = { todayStart: start.toISOString(), todayEnd: end.toISOString() };
  return useQuery({ queryKey: [...keys.counts, day], queryFn: () => api.tasks.counts(day) });
}

export const useTask = (id: string | null) =>
  useQuery({
    queryKey: keys.task(id ?? ""),
    queryFn: () => api.tasks.get(id!),
    enabled: !!id,
  });

export const useCategories = () => useQuery({ queryKey: keys.categories, queryFn: api.categories.list });

export const useAreas = () => useQuery({ queryKey: keys.areas, queryFn: api.areas.list });

/** The server's defaults (PlannerOptions.cs), used until the real settings arrive. */
const DEFAULT_SETTINGS: PlannerSettings = {
  focusStart: "10:00",
  focusEnd: "15:00",
  defaultMinutes: { deep: 90, quick: 30, normal: 30 },
};

/** The planner's settings; they change only with a deploy, so they are loaded once. */
export const usePlannerSettings = (): PlannerSettings =>
  useQuery({ queryKey: keys.plannerSettings, queryFn: api.planner.settings, staleTime: Infinity }).data ?? DEFAULT_SETTINGS;

/** The day's Google meetings. Each load asks Google, hence the long staleTime. */
export const useCalendarEvents = (date: string, enabled: boolean) =>
  useQuery({
    queryKey: keys.calendarEvents(date),
    queryFn: () => api.calendar.events(date),
    staleTime: 5 * 60_000,
    enabled,
  });

/**
 * The options of every task write. A plain function (not a hook) so the
 * queue and the optimistic updates can be tested without rendering React.
 */
export function taskWriteOptions(qc: QueryClient) {
  const settle = () => (isLastTaskWrite(qc) ? refresh(qc, AFTER_TASK_CHANGE) : undefined);
  const undo = (_error: Error, _variables: unknown, snapshot: Snapshot | undefined) => putBack(qc, snapshot);

  return {
    create: mutationOptions({
      ...TASK_WRITE,
      mutationFn: (input: CreateTaskInput) => api.tasks.create(input),
      onSettled: settle,
    }),
    update: mutationOptions({
      ...TASK_WRITE,
      // The PUT body is built when the request is actually sent (after the
      // writes queued before it), from the newest copy of the task in the
      // cache — see buildUpdateInput. `base` is only a fallback.
      mutationFn: ({ id, patch, base }: { id: string; patch: Partial<UpdateTaskInput>; base: Task }) =>
        api.tasks.update(id, buildUpdateInput(qc.getQueryData<Task>(keys.task(id)) ?? base, patch)),
      onMutate: ({ id, patch }) => showNow(qc, id, withPatch(patch)),
      onError: undo,
      onSettled: settle,
    }),
    remove: mutationOptions({ ...TASK_WRITE, mutationFn: (id: string) => api.tasks.remove(id), onSettled: settle }),
    complete: mutationOptions({
      ...TASK_WRITE,
      mutationFn: (id: string) => api.tasks.complete(id),
      onMutate: (id) => showDone(qc, id, true),
      onError: undo,
      onSettled: settle,
    }),
    reopen: mutationOptions({
      ...TASK_WRITE,
      mutationFn: (id: string) => api.tasks.reopen(id),
      onMutate: (id) => showDone(qc, id, false),
      onError: undo,
      onSettled: settle,
    }),
    setLock: mutationOptions({
      ...TASK_WRITE,
      mutationFn: ({ id, locked }: { id: string; locked: boolean }) => api.tasks.setLock(id, locked),
      onMutate: ({ id, locked }) => showNow(qc, id, (t) => ({ ...t, isPlanLocked: locked })),
      onError: undo,
      onSettled: settle,
    }),
    place: mutationOptions({
      ...TASK_WRITE,
      mutationFn: (id: string) => api.tasks.place(id),
      // It may have moved the deadline to today: a PUT waiting in the queue
      // is built from the cache and must not send the old one. Only what the
      // server changed: edits still in the queue stay in the cache.
      onSuccess: ({ id, dueAt, plannedStart, plannedEnd }) =>
        showNow(qc, id, (t) => ({ ...t, dueAt, plannedStart, plannedEnd })),
      onSettled: settle,
    }),
    setBlock: mutationOptions({
      ...TASK_WRITE,
      mutationFn: ({ id, start, end }: { id: string; start: string; end: string }) => api.tasks.setBlock(id, { start, end }),
      onMutate: ({ id, start, end }) =>
        showNow(qc, id, (t) => ({ ...t, plannedStart: start, plannedEnd: end, isPlanLocked: true, dueAt: dueInTodaysPlan(t.dueAt) })),
      // The deadline as the server set it, for a PUT waiting in the queue. Not
      // the times: the block may have been dragged on in the meantime.
      onSuccess: async ({ id, dueAt }) => void (await showNow(qc, id, (t) => ({ ...t, dueAt }))),
      onError: undo,
      onSettled: settle,
    }),
    planToday: mutationOptions({ ...TASK_WRITE, mutationFn: () => api.planner.planToday(), onSettled: settle }),
    addSubTask: mutationOptions({
      ...TASK_WRITE,
      mutationFn: ({ id, title }: { id: string; title: string }) => api.tasks.addSubTask(id, title),
      onSettled: settle,
    }),
    updateSubTask: mutationOptions({
      ...TASK_WRITE,
      mutationFn: ({ id, subId, patch }: { id: string; subId: string; patch: { title?: string; isDone?: boolean } }) =>
        api.tasks.updateSubTask(id, subId, patch),
      onMutate: ({ id, subId, patch }) =>
        showNow(qc, id, patch.isDone === undefined ? (t) => t : withSubTaskDone(subId, patch.isDone)),
      onError: undo,
      onSettled: settle,
    }),
    removeSubTask: mutationOptions({
      ...TASK_WRITE,
      mutationFn: ({ id, subId }: { id: string; subId: string }) => api.tasks.removeSubTask(id, subId),
      onSettled: settle,
    }),
  };
}

export function useTaskMutations() {
  const o = taskWriteOptions(useQueryClient());
  return {
    create: useMutation(o.create),
    update: useMutation(o.update),
    remove: useMutation(o.remove),
    complete: useMutation(o.complete),
    reopen: useMutation(o.reopen),
    setLock: useMutation(o.setLock),
    place: useMutation(o.place),
    setBlock: useMutation(o.setBlock),
    addSubTask: useMutation(o.addSubTask),
    updateSubTask: useMutation(o.updateSubTask),
    removeSubTask: useMutation(o.removeSubTask),
  };
}

export const usePlans = (areaId?: string) =>
  useQuery({ queryKey: keys.planList(areaId), queryFn: () => api.plans.list(areaId) });

/** One plan with all its days. */
export const usePlan = (id: string | undefined) =>
  useQuery({ queryKey: keys.plan(id ?? ""), queryFn: () => api.plans.get(id!), enabled: !!id });

/** What the plans will bring in the next seven days. */
export const useUpcomingPlans = () => useQuery({ queryKey: keys.upcomingPlans, queryFn: api.plans.upcoming });

/** A plan's changes wait in the queue of the task writes: they make, change and take away tasks. */
export function planWriteOptions(qc: QueryClient) {
  const settle = () => (isLastTaskWrite(qc) ? refresh(qc, AFTER_PLAN_CHANGE) : undefined);
  const lists = (areaId: string, change: (plans: Plan[]) => Plan[]) => {
    for (const key of [keys.planList(areaId), keys.planList()]) qc.setQueryData<Plan[]>(key, (old) => old && change(old));
  };
  // The answer is shown at once: the page to go back to already has it.
  const show = (plan: Plan) => {
    if (plan.days) qc.setQueryData(keys.plan(plan.id), plan);
    lists(plan.areaId, (plans) => (plans.some((p) => p.id === plan.id) ? plans.map((p) => (p.id === plan.id ? plan : p)) : [...plans, plan]));
  };
  return {
    create: mutationOptions({
      ...TASK_WRITE,
      mutationFn: (input: SavePlanInput) => api.plans.create(input),
      onSuccess: show,
      onSettled: settle,
    }),
    update: mutationOptions({
      ...TASK_WRITE,
      mutationFn: ({ id, input }: { id: string; input: SavePlanInput }) => api.plans.update(id, input),
      onSuccess: show,
      onSettled: settle,
    }),
    act: mutationOptions({
      ...TASK_WRITE,
      mutationFn: ({ id, action }: { id: string; action: "pause" | "resume" | "finish" }) => api.plans.act(id, action),
      onSuccess: show,
      onSettled: settle,
    }),
    remove: mutationOptions({
      ...TASK_WRITE,
      mutationFn: ({ id }: Plan) => api.plans.remove(id),
      onSuccess: (_, plan) => lists(plan.areaId, (plans) => plans.filter((p) => p.id !== plan.id)),
      onSettled: settle,
    }),
  };
}

export function usePlanMutations() {
  const o = planWriteOptions(useQueryClient());
  return { create: useMutation(o.create), update: useMutation(o.update), act: useMutation(o.act), remove: useMutation(o.remove) };
}

/** For a list: each row has its own "Plana qoy", with its own error. */
export const usePlaceTask = () => useMutation(taskWriteOptions(useQueryClient()).place);

export const usePlanToday = () => useMutation(taskWriteOptions(useQueryClient()).planToday);

export function useCategoryMutations() {
  const qc = useQueryClient();
  const settle = () => refresh(qc, AFTER_CATEGORY_CHANGE);
  return {
    create: useMutation({
      mutationFn: (input: { name: string; color: string }) => api.categories.create(input),
      onSettled: settle,
    }),
    remove: useMutation({ mutationFn: (id: string) => api.categories.remove(id), onSettled: settle }),
  };
}

export function useAreaMutations() {
  const qc = useQueryClient();
  const settle = () => refresh(qc, AFTER_AREA_CHANGE);
  // The list is changed at once: the area's own page looks itself up in it.
  const change = (to: (areas: Area[]) => Area[]) => qc.setQueryData<Area[]>(keys.areas, (old) => old && to(old));
  return {
    create: useMutation({
      mutationFn: (input: CreateAreaInput) => api.areas.create(input),
      onSuccess: (area) => void change((areas) => [...areas, area]),
      onSettled: settle,
    }),
    remove: useMutation({
      mutationFn: (id: string) => api.areas.remove(id),
      onSuccess: (_, id) => void change((areas) => areas.filter((a) => a.id !== id)),
      onSettled: settle,
    }),
  };
}

export const useActivity = (filter: { taskId?: string; action?: ActivityAction; limit?: number }) =>
  useInfiniteQuery({
    queryKey: [...keys.activity, "page", filter],
    queryFn: ({ pageParam }) => api.activity.page({ ...filter, cursor: pageParam }),
    initialPageParam: undefined as number | undefined,
    getNextPageParam: (last) => last.nextCursor ?? undefined,
  });

export const useActivitySummary = (from: string, to: string) =>
  useQuery({ queryKey: [...keys.activity, "summary", from, to], queryFn: () => api.activity.summary(from, to) });

export const useJournal = (date: string) =>
  useQuery({ queryKey: [...keys.journal, "day", date], queryFn: () => api.journal.get(date) });

export const useJournalList = () =>
  useQuery({ queryKey: [...keys.journal, "list"], queryFn: () => api.journal.list(10) });

export function useSaveJournal() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: ({ date, input }: { date: string; input: SaveJournalInput }) => api.journal.save(date, input),
    onSuccess: (saved) => qc.setQueryData([...keys.journal, "day", saved.date], saved),
    onSettled: () => qc.invalidateQueries({ queryKey: [...keys.journal, "list"] }),
  });
}

export const useStats = (from: string, to: string) =>
  useQuery({ queryKey: [...keys.stats, from, to], queryFn: () => api.stats(from, to) });
