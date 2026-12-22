// Mirrors the backend DTOs (System.Text.Json camelCase, enums as strings).
// Dates are ISO 8601 strings in UTC.

export type Priority = "Low" | "Medium" | "High";
export type Recurrence = "None" | "Daily" | "Weekdays" | "Weekly" | "Monthly";
/** Quick = Vacib iş, Deep = Dərin fokus, Normal = Adi (never planned automatically) — how the day planner treats a task. */
export type TaskKind = "Quick" | "Deep" | "Normal";
export type ActivityAction = "Created" | "Updated" | "Completed" | "Reopened" | "Deleted";
export type ActivityEntityType = "Task" | "SubTask";

export interface SubTask {
  id: string;
  title: string;
  isDone: boolean;
  order: number;
}

export interface Task {
  id: string;
  title: string;
  description: string | null;
  priority: Priority;
  dueAt: string | null;
  isCompleted: boolean;
  completedAt: string | null;
  categoryId: string | null;
  tags: string[];
  recurrence: Recurrence;
  seriesId: string;
  subTasks: SubTask[];
  createdAt: string;
  updatedAt: string;
  kind: TaskKind;
  /** Minutes, 5–480; null = the kind's default (see PlannerSettings). */
  estimateMinutes: number | null;
  /** The task's block in the day plan (UTC); set only by the server's planner. */
  plannedStart: string | null;
  plannedEnd: string | null;
  /** The block is fixed at its time. Changes only through the lock endpoints. */
  isPlanLocked: boolean;
}

export interface CreateTaskInput {
  title: string;
  description?: string | null;
  priority?: Priority;
  dueAt?: string | null;
  categoryId?: string | null;
  tags?: string[];
  recurrence?: Recurrence;
  subTasks?: string[];
  kind?: TaskKind;
  estimateMinutes?: number | null;
}

export interface UpdateTaskInput {
  title: string;
  description: string | null;
  priority: Priority;
  dueAt: string | null;
  categoryId: string | null;
  tags: string[];
  recurrence: Recurrence;
  kind: TaskKind;
  /** null is sent as "leave as is" (the server keeps the current value). */
  estimateMinutes: number | null;
}

export type UnplannedReason = "DailyLimit" | "NoFreeTime" | "NoTimeBeforeDeadline" | "RemovedInCalendar";

/** The answer to POST /api/plan. */
export interface DayPlan {
  day: string; // yyyy-MM-dd
  blocks: { taskId: string; start: string; end: string }[];
  unplanned: { taskId: string; reason: UnplannedReason }[];
}

/** A meeting from the user's Google Calendar. Never stored on the server. */
export interface Meeting {
  title: string;
  start: string;
  end: string;
}

/** The answer to GET /api/calendar/events. */
export interface CalendarEvents {
  events: Meeting[];
  /** The last time Google was read; null = never. */
  lastSyncAt: string | null;
  /** Why there are no events; null when Google was read. */
  error: string | null;
}

export interface PlannerSettings {
  /** The focus window, "HH:mm" local. */
  focusStart: string;
  focusEnd: string;
  defaultMinutes: { deep: number; quick: number; normal: number };
}

export interface CompleteTaskResult {
  task: Task;
  nextOccurrence: Task | null;
}

export interface TaskCounts {
  today: number;
  overdue: number;
  upcoming: number;
  allOpen: number;
  byCategory: Record<string, number>;
  /** Today's tasks by category; one without any is left out. */
  todayByCategory?: Record<string, { done: number; total: number }>;
}

export interface Category {
  id: string;
  name: string;
  color: string;
}

export type AreaIconName = "heart" | "pulse" | "book" | "target" | "bolt";

/** A category with a page of its own; the name and the color are the category's. */
export interface Area {
  id: string;
  categoryId: string;
  name: string;
  color: string;
  icon: AreaIconName;
  order: number;
}

/** Either a category that exists, or a name and a color for a new one. */
export interface CreateAreaInput {
  categoryId?: string;
  name?: string;
  color?: string;
  icon: AreaIconName;
}

export interface FieldChange {
  field: string;
  from: string | null;
  to: string | null;
}

export interface ActivityEntry {
  id: number;
  timestamp: string;
  entityType: ActivityEntityType;
  entityId: string;
  taskId: string | null;
  title: string;
  parentTitle: string | null;
  action: ActivityAction;
  changes: FieldChange[];
}

export interface ActivityPage {
  items: ActivityEntry[];
  nextCursor: number | null;
}

export interface ActivitySummary {
  created: number;
  completed: number;
  updated: number;
  deleted: number;
  completedTitles: string[];
}

export interface JournalEntry {
  date: string; // yyyy-MM-dd
  done: string | null;
  learned: string | null;
  blockers: string | null;
  tomorrowPlan: string | null;
  minutesSpent: number | null;
  updatedAt: string;
}

export interface SaveJournalInput {
  done: string | null;
  learned: string | null;
  blockers: string | null;
  tomorrowPlan: string | null;
  minutesSpent: number | null;
}

export interface DayStat {
  date: string;
  created: number;
  completed: number;
}

export interface GroupStat {
  key: string;
  name: string;
  color: string | null;
  total: number;
  completed: number;
}

export interface Habit {
  seriesId: string;
  title: string;
  recurrence: Recurrence;
  days: { date: string; done: boolean }[];
  currentStreak: number | null;
}

export interface Stats {
  from: string;
  to: string;
  createdCount: number;
  completedCount: number;
  previousCompletedCount: number;
  completionRate: number | null;
  overdueCount: number;
  bestStreak: { title: string; days: number } | null;
  perDay: DayStat[];
  byCategory: GroupStat[];
  byPriority: GroupStat[];
  habits: Habit[];
}
