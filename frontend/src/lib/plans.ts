import { addDays, addMonths, differenceInCalendarDays, endOfWeek, format, startOfMonth, startOfWeek } from "date-fns";
import { az } from "date-fns/locale";
import type { Plan, PlanCell, PlanKind, PlanSchedule, SavePlanInput, Task, TaskCounts } from "../api/types";
import { fromDateKey, toDateKey } from "./dates";
import { isFromEarlierDay } from "./today";

// Courses and routines: every text about them, and the counting of plan days.
// The server counts the same way (PlanRules.cs); both are tested with
// shared/plan-schedule-cases.json. Days are "yyyy-MM-dd" keys, as the API sends them.

// ---------------------------------------------------------------- texts

/** Monday first, like the bits of Plan.weekdays. */
export const WEEKDAYS = ["B.e", "Ç.a", "Ç", "C.a", "C", "Ş", "B"];
const WORKING_DAYS = 31;

/** What the texts need; the form's draft has it too. */
type Rules = Pick<Plan, "kind" | "schedule" | "weekdays" | "intervalDays" | "timeMode" | "fixedTime" | "length">;

/** "9 Yan" */
export const formatDay = (key: string) => format(fromDateKey(key), "d MMM", { locale: az });

/** "22 Dek – 20 Yan", or one day. */
const dayRange = (from: string, to: string) => (from === to ? formatDay(from) : `${formatDay(from)} – ${formatDay(to)}`);

/** "22 Dek-dən": the ending follows the last vowel of the short name. */
export function fromDay(key: string): string {
  const day = formatDay(key);
  const vowel = /[aıoueəiöü](?!.*[aıoueəiöü])/i.exec(day.toLocaleLowerCase("az"))?.[0] ?? "ə";
  return `${day}-${"aıou".includes(vowel) ? "dan" : "dən"}`;
}

export const intervalText = (days: number) => `${days} gündən bir`;

/** "Hər gün 12:00", "Ç.a, C.a, Ş · 07:00", "İş günləri 15:30", "2 gündən bir · gün ərzində". */
export function whenText(p: Rules): string {
  const time = p.timeMode === "Fixed" ? (p.fixedTime ?? "") : "gün ərzində";
  const weekdays = p.weekdays ?? 0;
  const short = p.schedule === "Daily" ? "Hər gün" : p.schedule === "Weekdays" && weekdays === WORKING_DAYS ? "İş günləri" : null;
  if (short) return p.timeMode === "Fixed" ? `${short} ${time}` : `${short} · ${time}`;
  const days =
    p.schedule === "EveryNDays" ? intervalText(p.intervalDays ?? 0) : WEEKDAYS.filter((_, i) => weekdays & (1 << i)).join(", ");
  return `${days} · ${time}`;
}

/** The whole line of a card: "Hər gün 12:00 · 5 dəq". */
export const scheduleText = (p: Rules & { durationMinutes: number }) => `${whenText(p)} · ${p.durationMinutes} dəq`;

/** A course is counted in days when it is daily, else in times. */
export const courseUnit = (schedule: PlanSchedule) => (schedule === "Daily" ? "gün" : "dəfə");

/** "30 gün", "24 dəfə" */
export const lengthText = (p: Rules) => `${p.length} ${courseUnit(p.schedule)}`;

/** "Kurs · 30 gün", "Rutin" */
export const kindText = (p: Rules) => (p.kind === "Course" ? `Kurs · ${lengthText(p)}` : "Rutin");

/** "10/30 gün" */
export const progressText = (p: Plan) => `${p.stats.done}/${lengthText(p)}`;

/** The right side of a course's card: "19 gün qalıb · 9 Yan bitir", "17 qalıb · 30 Yan bitir". */
export function restText(p: Plan): string {
  const { remaining, endDate } = p.stats;
  if (p.status === "Finished") return endDate ? `${formatDay(endDate)} bitib` : "bitib";
  const left = `${remaining}${p.schedule === "Daily" ? " gün" : ""} qalıb`;
  return endDate ? `${left} · ${formatDay(endDate)} bitir` : left;
}

/** "Kurs · 30 gün · 11 Dek – 9 Yan", "Rutin · 22 Dek-dən" */
export function detailText(p: Plan): string {
  if (p.kind === "Routine") return `Rutin · ${fromDay(p.startDate)}`;
  // Finished by hand before its first day: the end is not after the start.
  const end = p.stats.endDate && p.stats.endDate > p.startDate ? p.stats.endDate : p.startDate;
  return `${kindText(p)} · ${dayRange(p.startDate, end)}`;
}

/** A routine has no end to put off. */
export const missText = (p: Pick<Plan, "onMiss" | "kind">) =>
  p.onMiss === "Skip" ? "Keçilir, sabaha düşmür" : p.kind === "Course" ? "Sabaha keçir, kurs uzanır" : "Sabaha keçir";

/** "Növbəti: C.a 07:00"; a date when it is a week away or more. Null when today is a plan day. */
export function nextText(p: Plan, now = new Date()): string | null {
  const next = p.stats.nextDate;
  if (!next) return null;
  const date = fromDateKey(next);
  const day = differenceInCalendarDays(date, now) < 7 ? WEEKDAYS[(date.getDay() + 6) % 7] : formatDay(next);
  return `Növbəti: ${day}${p.fixedTime ? ` ${p.fixedTime}` : ""}`;
}

const isCurrent = (p: Plan) => p.status !== "Finished";
export const currentCourses = (plans: Plan[]) => plans.filter((p) => p.kind === "Course" && isCurrent(p));
export const currentRoutines = (plans: Plan[]) => plans.filter((p) => p.kind === "Routine" && isCurrent(p));

/** Under an area's name: "2 kurs · 3 rutin · bu gün 1/5 edildi". Without plans, only today. */
export function areaSummary(plans: Plan[], { done, total }: { done: number; total: number }): string {
  const courses = currentCourses(plans).length;
  const routines = currentRoutines(plans).length;
  return [
    courses > 0 ? `${courses} kurs` : null,
    routines > 0 ? `${routines} rutin` : null,
    total > 0 ? `bu gün ${done}/${total} edildi` : "bu gün iş yoxdur",
  ]
    .filter(Boolean)
    .join(" · ");
}

/** On a card of "Sahələr": "3 rutin · ən uzun seriya 12 gün", "1 rutin · seriya 9 gün"; null without routines. */
export function routinesText(plans: Plan[]): string | null {
  const active = plans.filter((p) => p.kind === "Routine" && p.status === "Active");
  if (active.length === 0) return null;
  const best = Math.max(...active.map((p) => p.stats.streak ?? 0));
  return `${active.length} rutin · ${active.length > 1 ? "ən uzun " : ""}seriya ${best} gün`;
}

/** Why a plan's task has no date to change (the server refuses another day too). */
export const PLAN_TASK_STAYS = 'Plan işi başqa günə keçmir: planın "Buraxılanda" ayarı idarə edir.';

/** Beside a plan's task: "kurs · 11/30" or "rutin"; null for another task. */
export function planMeta(t: Task, plans: Plan[]): string | null {
  const plan = t.planId ? plans.find((p) => p.id === t.planId) : undefined;
  return plan ? timeMeta({ kind: plan.kind, number: t.planNumber, length: plan.length }) : null;
}

/** The same for a day to come. */
export const timeMeta = (p: { kind: PlanKind; number?: number | null; length: number | null }) =>
  p.kind === "Course" ? `kurs · ${p.number}/${p.length}` : "rutin";

const CELL_NAMES: Record<PlanCell, string> = {
  done: "edildi",
  missed: "buraxıldı",
  today: "bu gün",
  upcoming: "qarşıda",
  off: "plan günü deyil",
};
export const cellName = (cell: PlanCell) => CELL_NAMES[cell];

/** The squares in words, for screen readers: "10 edildi, 1 buraxıldı, 19 qarşıda". */
export function cellsText(cells: PlanCell[]): string {
  const count = (cell: PlanCell) => cells.filter((c) => c === cell).length;
  return (["done", "missed", "today", "upcoming"] as const)
    .filter((c) => count(c) > 0)
    .map((c) => (c === "today" ? "bu gün" : `${count(c)} ${CELL_NAMES[c]}`))
    .join(", ");
}

/** Done today, as the squares show it. */
export const isDoneToday = (p: Plan) => p.last14?.at(-1) === "done";

/** Today's tasks of all plans; a deleted plan's are no longer counted. */
export function plansToday(plans: Plan[]): { done: number; total: number } {
  const today = plans.filter((p) => p.todayTaskId);
  const isOpen = (p: Plan) => (p.strip ?? p.last14 ?? []).includes("today");
  return { done: today.filter((p) => !isOpen(p)).length, total: today.length };
}

/** What an address under an area shows: a plan, a form, or neither. */
export function planRoute(pathname: string): { planId?: string; form?: "new" | "edit" } {
  const [, id, edit] = /^\/areas\/[^/]+\/plans\/([^/]+)(\/edit)?\/?$/.exec(pathname) ?? [];
  if (!id) return {};
  return id === "new" ? { form: "new" } : { planId: id, form: edit ? "edit" : undefined };
}

// ---------------------------------------------------------------- counting days

type Schedule = Pick<Plan, "schedule" | "weekdays" | "intervalDays" | "startDate">;

function isPlanDay(s: Schedule, date: Date): boolean {
  if (s.schedule === "Weekdays") return ((s.weekdays ?? 0) & (1 << ((date.getDay() + 6) % 7))) !== 0;
  if (s.schedule === "EveryNDays") return differenceInCalendarDays(date, fromDateKey(s.startDate)) % (s.intervalDays ?? 1) === 0;
  return true;
}

/** The first `count` plan days from a day on (itself included). None without a weekday. */
export function planDays(s: Schedule, from: string, count: number): string[] {
  if (s.schedule === "Weekdays" && !s.weekdays) return [];
  const days: string[] = [];
  for (let d = fromDateKey(from > s.startDate ? from : s.startDate); days.length < count; d = addDays(d, 1)) {
    if (isPlanDay(s, d)) days.push(toDateKey(d));
  }
  return days;
}

// ---------------------------------------------------------------- the form

export const DURATIONS = [5, 10, 15, 30, 45, 60];
export const INTERVAL = { min: 2, max: 7 };
export const LENGTH = { min: 1, max: 365 };
export const MAX_START_IN_DAYS = 60;

export type PlanDraft = Required<{ [K in keyof SavePlanInput]: NonNullable<SavePlanInput[K]> }>;

export const newDraft = (areaId: string, now = new Date()): PlanDraft => ({
  areaId,
  title: "",
  kind: "Course",
  schedule: "Daily",
  weekdays: 0,
  intervalDays: 2,
  timeMode: "Fixed",
  fixedTime: "09:00",
  durationMinutes: 15,
  length: 30,
  startDate: toDateKey(now),
  onMiss: "Skip",
});

/** A plan's own values; where it has none, those of a new plan. */
export function draftOf(p: Plan): PlanDraft {
  const { areaId, title, kind, schedule, timeMode, durationMinutes, startDate, onMiss } = p;
  const empty = newDraft(areaId);
  return {
    areaId, title, kind, schedule, timeMode, durationMinutes, startDate, onMiss,
    weekdays: p.weekdays ?? empty.weekdays,
    intervalDays: p.intervalDays ?? empty.intervalDays,
    fixedTime: p.fixedTime ?? empty.fixedTime,
    length: p.length ?? empty.length,
  };
}

/** Only what belongs to the chosen kind, schedule and time. */
export const toPlanInput = (d: PlanDraft): SavePlanInput => ({
  ...d,
  title: d.title.trim(),
  weekdays: d.schedule === "Weekdays" ? d.weekdays : null,
  intervalDays: d.schedule === "EveryNDays" ? d.intervalDays : null,
  fixedTime: d.timeMode === "Fixed" ? d.fixedTime : null,
  length: d.kind === "Course" ? d.length : null,
});

export type DraftErrors = Partial<Record<"title" | "weekdays" | "fixedTime" | "length" | "startDate", string>>;

/** What can be wrong in the form, in the server's words. `used`: the times of a started course already used up. */
export function draftErrors(d: PlanDraft, { now = new Date(), plan }: { now?: Date; plan?: Plan } = {}): DraftErrors {
  const errors: DraftErrors = {};
  if (!d.title.trim()) errors.title = "Ad boş ola bilməz.";
  if (d.schedule === "Weekdays" && !d.weekdays) errors.weekdays = "Ən azı bir həftə günü seç.";
  if (d.timeMode === "Fixed" && !d.fixedTime) errors.fixedTime = "Saatı yaz (məs. 09:00).";
  const used = plan ? usedTimes(plan, d) : 0;
  if (d.kind === "Course" && d.length < used) errors.length = `Kursun artıq ${used} dəfəsi istifadə olunub, ondan az ola bilməz.`;
  if (d.startDate !== plan?.startDate && (d.startDate < toDateKey(now) || d.startDate > toDateKey(addDays(now, MAX_START_IN_DAYS)))) {
    errors.startDate = `Başlanğıc bu gündən ən çox ${MAX_START_IN_DAYS} gün sonra ola bilər.`;
  }
  return errors;
}

const usedTimes = (plan: Plan, d: Pick<PlanDraft, "onMiss">) => plan.stats.done + (d.onMiss === "Skip" ? plan.stats.missed : 0);

/** The days of a course that are still to come by the draft; for an edited one, today's row counts as it is. */
export function courseDays(d: PlanDraft, now = new Date(), plan?: Plan): string[] {
  const today = toDateKey(now);
  const left = Math.max(0, d.length - (plan ? usedTimes(plan, d) : 0));
  const todays = plan?.days?.find((x) => x.date === today)?.status;
  if (todays === "today") return left === 0 ? [] : [today, ...planDays(d, toDateKey(addDays(now, 1)), left - 1)];
  return planDays(d, todays ? toDateKey(addDays(now, 1)) : today, left);
}

/** The card at the end of the form; null while the days are not known. */
export function previewText(d: PlanDraft, now = new Date(), plan?: Plan): { title: string; text: string } | null {
  if (Object.keys(draftErrors(d, { now, plan })).some((field) => field !== "title")) return null;
  const when = whenText(d).replace(/^(Hər|İş)/, (word) => word.toLocaleLowerCase("az"));
  const rest = `${when} · "Bu gün"ə özü düşəcək`;
  if (d.kind === "Routine") return { title: "Hər plan günü bir tapşırıq", text: `${fromDay(d.startDate)} · ${rest}` };
  const days = courseDays(d, now, plan);
  if (days.length === 0) return { title: "Kurs bitəcək", text: "Bütün dəfələri istifadə olunub" };
  return { title: `${days.length} tapşırıq yaranacaq`, text: `${dayRange(days[0]!, days.at(-1)!)} · ${rest}` };
}

// ---------------------------------------------------------------- the calendar

export interface CalendarDay {
  key: string;
  day: number;
  cell: PlanCell;
}

export interface CalendarView {
  /** "Dekabr – Yanvar" */
  title: string;
  /** Whole weeks, Monday first. */
  days: CalendarDay[];
  /** Null: the whole course is on screen. Otherwise whether there is a month before and after. */
  paging: { back: boolean; forward: boolean } | null;
}

const WHOLE_RANGE_DAYS = 42;
const monthName = (d: Date) => format(d, "LLLL", { locale: az });

/** A course of up to six weeks is shown whole, anything longer by months; `month` counts from the current one. */
export function calendarView(p: Plan, month = 0, now = new Date()): CalendarView {
  const cells = new Map<string, PlanCell>([
    ...(p.upcoming ?? []).map((d) => [d, "upcoming"] as const),
    ...(p.days ?? []).map((d) => [d.date, d.status] as const),
  ]);
  const known = [...cells.keys(), p.startDate].sort();
  const first = fromDateKey(known[0]!);
  const last = fromDateKey(known.at(-1)!);
  const whole = p.kind === "Course" && differenceInCalendarDays(last, first) < WHOLE_RANGE_DAYS;

  const shown = addMonths(startOfMonth(now), month);
  const from = whole ? first : shown;
  const to = whole ? last : addDays(addMonths(shown, 1), -1);

  const days: CalendarDay[] = [];
  const end = endOfWeek(to, { weekStartsOn: 1 });
  for (let d = startOfWeek(from, { weekStartsOn: 1 }); d <= end; d = addDays(d, 1)) {
    const key = toDateKey(d);
    days.push({ key, day: d.getDate(), cell: cells.get(key) ?? "off" });
  }
  const year = shown.getFullYear() === now.getFullYear() ? "" : ` ${shown.getFullYear()}`;
  return {
    title: !whole ? monthName(shown) + year : monthName(from) === monthName(to) ? monthName(from) : `${monthName(from)} – ${monthName(to)}`,
    days,
    paging: whole ? null : { back: first < from, forward: last > to },
  };
}

// ---------------------------------------------------------------- the cache

/** Today's square: the open one, else the last that is no longer ahead. */
function withTodaysCell(cells: PlanCell[], from: PlanCell, to: PlanCell): PlanCell[] {
  const at = cells.lastIndexOf(from);
  return at < 0 ? cells : cells.with(at, to);
}

/** The plan as it will be when today's task of it is completed or reopened. Any other task changes nothing. */
export function withPlanTaskDone(p: Plan, taskId: string, isDone: boolean): Plan {
  if (p.todayTaskId !== taskId) return p;
  const [from, to]: [PlanCell, PlanCell] = isDone ? ["today", "done"] : ["done", "today"];
  const cells = p.strip ?? p.last14 ?? [];
  if (isDone !== cells.includes("today")) return p; // it is so already
  const step = isDone ? 1 : -1;
  const { stats } = p;
  return {
    ...p,
    stats: {
      ...stats,
      done: stats.done + step,
      remaining: stats.remaining === null ? null : stats.remaining - step,
      streak: stats.streak === null ? null : stats.streak + step,
    },
    strip: p.strip && withTodaysCell(p.strip, from, to),
    last14: p.last14 && withTodaysCell(p.last14, from, to),
    days: p.days?.map((d, i, all) => (i === all.length - 1 ? { ...d, status: to } : d)),
  };
}

/** The same for a cached value: a list of plans or one plan. */
export const updateCachedPlans = (cached: unknown, taskId: string, isDone: boolean): unknown =>
  Array.isArray(cached)
    ? (cached as Plan[]).map((p) => withPlanTaskDone(p, taskId, isDone))
    : cached
      ? withPlanTaskDone(cached as Plan, taskId, isDone)
      : cached;

/** An area's number in the sidebar and on its card. An overdue task joins the total when it is done. */
export function withAreaDone(counts: TaskCounts, t: Task, isDone: boolean, now = new Date()): TaskCounts {
  const old = t.categoryId ? counts.todayByCategory?.[t.categoryId] : undefined;
  if (!old || !t.dueAt || t.isCompleted === isDone) return counts;
  const step = isDone ? 1 : -1;
  const late = isFromEarlierDay({ ...t, isCompleted: false }, now);
  const next = { done: old.done + step, total: old.total + (late ? step : 0) };
  return { ...counts, todayByCategory: { ...counts.todayByCategory, [t.categoryId!]: next } };
}
