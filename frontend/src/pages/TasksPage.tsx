import { useEffect, useMemo, useRef, useState, type ComponentProps } from "react";
import { useParams, useSearchParams } from "react-router";
import type { TaskQuery } from "../api/client";
import { useAreas, useCalendarEvents, useCategories, usePlannerSettings, usePlans, usePlanToday, useTaskMutations, useTasks } from "../api/hooks";
import type { Category, Task } from "../api/types";
import { BottomSheet } from "../components/BottomSheet";
import { CalendarLost } from "../components/CalendarLost";
import { DayGrid } from "../components/DayGrid";
import { ErrorBox } from "../components/ErrorBox";
import { PlusIcon, RepeatIcon, SearchIcon } from "../components/Icons";
import { ListChips } from "../components/ListChips";
import { OverdueBar } from "../components/OverdueBar";
import { PlanEmpty } from "../components/PlanEmpty";
import { PlanLegend } from "../components/PlanLegend";
import { QuickAdd } from "../components/QuickAdd";
import { Segmented } from "../components/Segmented";
import { TaskDetail } from "../components/TaskDetail";
import { TaskRow } from "../components/TaskRow";
import { UnplannedLine, UnplannedPanel } from "../components/UnplannedTasks";
import { UpcomingPlans } from "../components/UpcomingPlans";
import { formatDayHeading, formatLongDate, formatTime, todayPlanRange, todayRange, toDateKey } from "../lib/dates";
import { planTaskArea } from "../lib/areas";
import { blockLength, dropTimes, span } from "../lib/dayGrid";
import { plannedMinutes } from "../lib/labels";
import { meetingBlocks, meetingsView, readMeetings } from "../lib/meetings";
import { planMeta } from "../lib/plans";
import { emptyPlanSummary, groupToday, moveDue, ofToday, todaySummary, type TodayGroups } from "../lib/today";
import { hidePlanEmpty, isPlanEmptyHidden, readTodayView, saveTodayView } from "../lib/todayView";
import { todayQueries } from "../lib/todayCache";
import { usePhone } from "../lib/usePhone";
import { usePlanDrag } from "../lib/usePlanDrag";
import { useOffWhileWaking, useWaking } from "../lib/waking";

export type TaskView = "today" | "upcoming" | "all" | "completed" | "category";

type Filter = "all" | "high" | "overdue" | "recurring";

const FILTERS: { value: Filter; label: string }[] = [
  { value: "all", label: "Hamısı" },
  { value: "high", label: "Yüksək prioritet" },
  { value: "overdue", label: "Gecikən" },
  { value: "recurring", label: "Təkrarlanan" },
];

export function TasksPage({ view }: { view: TaskView }) {
  const { id: categoryId } = useParams();
  const [params, setParams] = useSearchParams();
  const selectedId = params.get("task");
  const phone = usePhone();
  const [adding, setAdding] = useState(false); // the phone's quick add sheet
  const addInput = useRef<HTMLInputElement>(null);
  const tag = params.get("tag") ?? undefined;

  const [filter, setFilter] = useState<Filter>("all");
  const [searchText, setSearchText] = useState("");
  const search = useDebounced(searchText.trim(), 250);

  const { data: categories = [] } = useCategories();
  const categoryById = useMemo(() => new Map(categories.map((c) => [c.id, c])), [categories]);
  const category = categoryId ? categoryById.get(categoryId) : undefined;
  const { data: areas = [] } = useAreas();
  const { data: plans = [] } = usePlans();
  const areaOf = (t: Task) => planTaskArea(t, areas, plans);

  // Recomputed each render; cheap. Day boundaries are local, sent as UTC.
  const now = new Date();
  const { end } = todayRange(now);
  const todays = todayQueries(now);

  // The server is still waking up: this is the kept data, to look at and to complete.
  const { since: waking, waiting } = useWaking();
  const off = useOffWhileWaking();

  const base: TaskQuery = { search: search || undefined, tag };
  const openQuery: TaskQuery = useMemo(() => {
    switch (view) {
      case "today":
        return { ...base, ...todays.open };
      case "upcoming":
        return { ...base, status: "open", dueAfter: end.toISOString() };
      case "completed":
        return { ...base, status: "completed", limit: 200 };
      case "category":
        return { ...base, status: "open", categoryId };
      default:
        return { ...base, status: "open" };
    }
  }, [view, categoryId, search, tag, toDateKey(now)]);

  const doneTodayQuery: TaskQuery = { ...base, ...todays.done };

  const main = useTasks(openQuery);
  const doneToday = useTasks(doneTodayQuery, view === "today");
  const m = useTaskMutations();

  const select = (id: string | null) => {
    const next = new URLSearchParams(params);
    if (id) next.set("task", id);
    else next.delete("task");
    setParams(next, { replace: true });
  };

  const dropTag = () => {
    const next = new URLSearchParams(params);
    next.delete("tag");
    setParams(next);
  };

  // The checkbox changes at once (optimistic); if the server refuses, it
  // flips back and toggleError explains why.
  const toggle = (t: Task) => {
    m.setBlock.reset();
    if (t.isCompleted) {
      m.complete.reset();
      m.reopen.mutate(t.id);
    } else {
      m.reopen.reset();
      m.complete.mutate(t.id);
    }
  };
  const toggleError = m.complete.error ?? m.reopen.error ?? m.setBlock.error;

  const isOverdue = (t: Task) => !t.isCompleted && !!t.dueAt && new Date(t.dueAt) < now;

  // One PUT per task, through the write queue. All answers are awaited: the
  // mutation's own error state would only tell about the last one.
  const [moveError, setMoveError] = useState<string | null>(null);
  const moveOverdue = async (list: Task[], daysFromToday: 0 | 1) => {
    setMoveError(null);
    const results = await Promise.allSettled(
      list.map((t) => m.update.mutateAsync({ id: t.id, patch: { dueAt: moveDue(t.dueAt!, daysFromToday) }, base: t })),
    );
    const failed = results.find((r) => r.status === "rejected");
    if (failed) setMoveError(failed.reason instanceof Error ? failed.reason.message : String(failed.reason));
  };
  const saveError = toggleError?.message ?? moveError;

  const applyFilter = (list: Task[]) =>
    list.filter((t) => {
      if (filter === "high") return t.priority === "High";
      if (filter === "overdue") return isOverdue(t);
      if (filter === "recurring") return t.recurrence !== "None";
      return true;
    });

  const tasks = applyFilter(main.data ?? []);
  const today = view === "today" ? groupToday([...(main.data ?? []), ...(doneToday.data ?? [])], now) : null;
  const loading = main.isLoading || doneToday.isLoading;

  // "Bu gün" as a list or as a plan. A search or a tag gives a list of
  // results, whatever the switch was set to.
  const [mode, setMode] = useState(readTodayView);
  const showPlan = view === "today" && mode === "plan" && !searchText && !search && !tag;
  const switchMode = (next: typeof mode) => {
    setMode(next);
    saveTodayView(next);
    if (next === "plan") {
      setSearchText("");
      if (tag) dropTag();
    }
  };
  const blocks = today ? [...today.planned, ...today.done.filter((t) => todayPlanRange(t, now) !== null)] : [];

  // No block at all today: an invitation to plan, until "Özüm qururam" is pressed (for this day).
  const settings = usePlannerSettings();
  const dayKey = toDateKey(now);
  const [selfPlanned, setSelfPlanned] = useState<string | null>(null);
  const planEmpty = blocks.length === 0 && selfPlanned !== dayKey && !isPlanEmptyHidden(dayKey);

  // Google's meetings; when it cannot be read, the last ones this device has kept (see keepToday).
  const calendar = useCalendarEvents(dayKey, showPlan);
  const { meetings, lost } = useMemo(() => {
    const view = meetingsView(calendar.data, readMeetings(dayKey));
    return { meetings: meetingBlocks(view.meetings, dayKey), lost: view.lost };
  }, [calendar.data, dayKey]);

  const planReady = showPlan && !loading && !main.error && !planEmpty;
  const leftover = today?.overdue.filter((t) => todayPlanRange(t, now) === null) ?? [];
  const unplanned = today?.unplanned ?? [];

  // Dragging into and within the grid: a block keeps its length, a card gets the task's.
  const canDrag = !phone && !waking;
  const drag = usePlanDrag({
    planned: blocks,
    meetings,
    lengthOf: (t) => {
      const { start, end } = todayPlanRange(t) === null ? { start: 0, end: plannedMinutes(t, settings) } : span(t);
      return blockLength(end - start);
    },
    onDrop: (t, target) => {
      const times = dropTimes(target, new Date());
      if (t.plannedStart && Date.parse(t.plannedStart) === Date.parse(times.start)) return; // back where it was
      m.complete.reset();
      m.reopen.reset();
      m.setBlock.mutate({ id: t.id, ...times });
    },
  });

  const plan = usePlanToday();
  const [noPlaceFor, setNoPlaceFor] = useState(0);
  const planToday = () => {
    setNoPlaceFor(0);
    plan.mutate(undefined, {
      // A block whose event the user deleted in Google was not short of room.
      onSuccess: (p) => setNoPlaceFor(p.unplanned.filter((u) => u.reason !== "RemovedInCalendar").length),
    });
  };
  useEffect(() => {
    if (noPlaceFor === 0) return;
    const id = setTimeout(() => setNoPlaceFor(0), 5000);
    return () => clearTimeout(id);
  }, [noPlaceFor]);

  const rowProps = (t: Task) => ({
    task: t,
    category: t.categoryId ? categoryById.get(t.categoryId) : undefined,
    area: areaOf(t),
    plan: planMeta(t, plans),
    selected: t.id === selectedId,
    overdue: isOverdue(t),
    onToday: view === "today",
    onSelect: () => select(t.id === selectedId ? null : t.id),
    onToggle: () => toggle(t),
  });

  const heading = headingFor(view, category);

  const canAdd = view !== "completed";
  const newTaskDefaults = {
    categoryId: view === "category" ? categoryId : undefined,
    // On "Today", a line without a date still lands in today.
    dueAt: view === "today" ? new Date(end.getTime() - 59_999).toISOString() : undefined,
  };

  return (
    <div className="page">
      {phone && (view === "all" || view === "completed" || view === "category") ? <ListChips categories={categories} /> : null}

      <header className={view === "today" ? "page-header today-header" : "page-header"}>
        <div>
          <p className="eyebrow">{view === "today" ? formatLongDate(now) : heading.sub}</p>
          <h1 className="page-title">
            {category ? <span className="swatch lg" style={{ background: category.color }} /> : null}
            {heading.title}
          </h1>
          {/* The day as a whole: not shown while a search or a tag leaves only a part of it. */}
          {today && (waking || waiting > 0) ? (
            <p className="day-summary" role="status">
              {waking ? `Server oyanır… son görünüş ${formatTime(new Date(waking))}` : "Göndərilir…"}
              {waiting > 0 ? ` · ${waiting} dəyişiklik gözləyir` : null}
            </p>
          ) : today ? (
            <p className="day-summary">{loading || main.error || search || tag ? null : todaySummary(today, now)}</p>
          ) : null}
        </div>
        <div className="header-actions">
          <SearchBox value={searchText} onChange={setSearchText} collapsible={view === "today"} />
          {view === "today" ? (
            <Segmented
              label="Görünüş"
              options={[
                { value: "list", label: "Siyahı" },
                { value: "plan", label: "Plan" },
              ]}
              value={showPlan ? "plan" : "list"}
              onChange={switchMode}
            />
          ) : null}
        </div>
        {showPlan ? (
          <div className="refresh-plan">
            <span className="muted small" role="status">
              {noPlaceFor > 0 ? `${noPlaceFor} iş üçün yer tapılmadı` : null}
            </span>
            <button type="button" className="btn btn-outline btn-sm" title={off.title} disabled={off.disabled || plan.isPending} onClick={planToday}>
              {plan.isPending ? <span className="spinner" /> : <RepeatIcon size={14} />} Planı yenilə
            </button>
          </div>
        ) : null}
      </header>

      <div className="split">
        <section className="list-col" aria-label="Tapşırıq siyahısı">
          {canAdd && !phone ? <QuickAdd defaults={newTaskDefaults} onCreated={(id) => select(id)} /> : null}

          {view !== "today" || tag ? (
            <div className="chips" role="group" aria-label="Filtr">
              {view !== "today"
                ? FILTERS.map((f) => (
                    <button
                      key={f.value}
                      type="button"
                      className={filter === f.value ? "chip active" : "chip"}
                      aria-pressed={filter === f.value}
                      onClick={() => setFilter(f.value)}
                    >
                      {f.label}
                    </button>
                  ))
                : null}
              {tag ? (
                <button
                  type="button"
                  className="chip active"
                  onClick={dropTag}
                >
                  #{tag} ✕
                </button>
              ) : null}
            </div>
          ) : null}

          {/* Not tasks: a search or a filter would not go through them. */}
          {view === "upcoming" && filter === "all" && !searchText && !search && !tag ? <UpcomingPlans /> : null}

          {today ? <OverdueBar tasks={today.overdue} onMove={moveOverdue} onOpen={(t) => select(t.id)} /> : null}

          {loading ? <TaskListSkeleton /> : null}
          {main.error ? <ErrorBox message={main.error.message} /> : null}
          {saveError ? (
            <p className="form-error" role="alert">
              Dəyişiklik saxlanmadı: {saveError}
            </p>
          ) : null}
          {plan.error ? (
            <p className="form-error" role="alert">
              Plan yenilənmədi: {plan.error.message}
            </p>
          ) : null}

          {planReady && phone ? (
            <UnplannedLine leftover={leftover} unplanned={unplanned} categoryById={categoryById} onOpen={(t) => select(t.id)} />
          ) : null}

          {showPlan && !loading && !main.error && lost ? <CalendarLost since={lost.since} /> : null}

          {today && showPlan && !loading && !main.error ? <PlanLegend tasks={ofToday(today, now)} areaOf={areaOf} /> : null}

          {loading ? null : today && showPlan ? (
            main.error ? null : (
              <DayGrid
                planned={blocks}
                meetings={meetings}
                meetingsOld={lost !== null}
                categoryById={categoryById}
                areaOf={areaOf}
                selectedId={selectedId}
                onSelect={(id) => select(id === selectedId ? null : id)}
                onToggle={toggle}
                drag={drag}
                canDrag={canDrag}
              >
                {planEmpty ? (
                  <PlanEmpty
                    summary={emptyPlanSummary(today, settings)}
                    planning={plan.isPending}
                    onPlan={planToday}
                    onSelf={() => {
                      setSelfPlanned(dayKey);
                      hidePlanEmpty(dayKey);
                    }}
                  />
                ) : null}
              </DayGrid>
            )
          ) : today ? (
            <TodayList groups={today} rowProps={rowProps} loaded={!main.error} />
          ) : view === "upcoming" || view === "completed" ? (
            <GroupedByDay tasks={tasks} by={view === "completed" ? "completedAt" : "dueAt"} rowProps={rowProps} />
          ) : (
            <TaskSection title={null} tasks={tasks} rowProps={rowProps} empty={!main.isLoading} />
          )}
        </section>

        {phone ? null : selectedId ? (
          <TaskDetail taskId={selectedId} onClose={() => select(null)} />
        ) : planReady && leftover.length + unplanned.length > 0 ? (
          <UnplannedPanel
            leftover={leftover}
            unplanned={unplanned}
            categoryById={categoryById}
            onOpen={(t) => select(t.id)}
            drag={drag}
          />
        ) : null}
      </div>

      {selectedId && phone ? (
        <BottomSheet label="Tapşırıq detalları" onClose={() => select(null)}>
          <TaskDetail taskId={selectedId} onClose={() => select(null)} />
        </BottomSheet>
      ) : null}

      {canAdd && phone ? (
        <button type="button" className="fab" aria-label="Tapşırıq əlavə et" aria-haspopup="dialog" {...off} onClick={() => setAdding(true)}>
          <PlusIcon size={24} />
        </button>
      ) : null}
      {canAdd && phone && adding ? (
        <BottomSheet label="Tapşırıq əlavə et" onClose={() => setAdding(false)} initialFocus={addInput}>
          <QuickAdd defaults={newTaskDefaults} onCreated={() => setAdding(false)} inSheet inputRef={addInput} />
        </BottomSheet>
      ) : null}
    </div>
  );
}

type RowProps = (t: Task) => ComponentProps<typeof TaskRow>;

/** One card with up to three groups; an empty group is left out. */
function TodayList({ groups, rowProps, loaded }: { groups: TodayGroups; rowProps: RowProps; loaded: boolean }) {
  const shown = [
    { title: "Planlı", tasks: groups.planned },
    { title: "Plansız", tasks: groups.unplanned },
    { title: "Tamamlanan", tasks: groups.done },
  ].filter((g) => g.tasks.length > 0);

  // Only overdue tasks: the bar above says it all.
  if (shown.length === 0) return loaded && groups.overdue.length === 0 ? <EmptyState /> : null;

  return (
    <div className="task-list">
      {shown.map((g) => (
        <section key={g.title} className="task-group" aria-label={g.title}>
          <h2 className="group-title">
            {g.title} · {g.tasks.length}
          </h2>
          {g.tasks.map((t) => (
            <TaskRow key={t.id} {...rowProps(t)} />
          ))}
        </section>
      ))}
    </div>
  );
}

/**
 * The search field. Collapsible ("Bu gün"): an icon button until it is
 * pressed; left empty, it closes again on Esc or when the focus leaves.
 */
function SearchBox({ value, onChange, collapsible }: { value: string; onChange: (v: string) => void; collapsible: boolean }) {
  const [opened, setOpened] = useState(false);
  const button = useRef<HTMLButtonElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const moveFocus = useRef(false); // only after a click or Esc, not on the first render or on blur
  const open = !collapsible || opened || value !== "";

  useEffect(() => {
    if (moveFocus.current) (open ? input : button).current?.focus();
    moveFocus.current = false;
  }, [open]);

  if (!open) {
    return (
      <button
        ref={button}
        type="button"
        className="icon-btn search-btn"
        aria-label="Axtar"
        onClick={() => {
          moveFocus.current = true;
          setOpened(true);
        }}
      >
        <SearchIcon />
      </button>
    );
  }

  return (
    <label className="search">
      <SearchIcon size={16} />
      <span className="sr-only">Axtar</span>
      <input
        ref={input}
        type="search"
        placeholder="Tapşırıq axtar…"
        value={value}
        onChange={(e) => onChange(e.target.value)}
        onBlur={() => setOpened(false)}
        onKeyDown={(e) => {
          if (e.key !== "Escape" || !collapsible || value !== "") return; // with text, Esc clears it (the browser's own)
          moveFocus.current = true;
          setOpened(false);
        }}
      />
    </label>
  );
}

function GroupedByDay({ tasks, by, rowProps }: { tasks: Task[]; by: "dueAt" | "completedAt"; rowProps: RowProps }) {
  const groups = new Map<string, Task[]>();
  for (const t of tasks) {
    const iso = t[by];
    if (!iso) continue;
    const key = toDateKey(new Date(iso));
    groups.set(key, [...(groups.get(key) ?? []), t]);
  }

  if (groups.size === 0) return <EmptyState />;

  return (
    <>
      {[...groups.entries()].map(([key, list]) => (
        <TaskSection
          key={key}
          title={`${formatDayHeading(new Date(list[0]![by]!))} · ${list.length}`}
          tasks={list}
          rowProps={rowProps}
        />
      ))}
    </>
  );
}

function TaskSection({
  title,
  tasks,
  rowProps,
  empty,
}: {
  title: string | null;
  tasks: Task[];
  rowProps: RowProps;
  empty?: boolean;
}) {
  return (
    <div className="stack-8">
      {title ? <h2 className="section-title">{title}</h2> : null}
      {tasks.length > 0 ? (
        <div className="task-list">
          {tasks.map((t) => (
            <TaskRow key={t.id} {...rowProps(t)} />
          ))}
        </div>
      ) : null}
      {tasks.length === 0 && empty ? <EmptyState /> : null}
    </div>
  );
}

function TaskListSkeleton() {
  return (
    <div className="task-list" role="status">
      <span className="sr-only">Yüklənir…</span>
      {Array.from({ length: 6 }, (_, i) => (
        <div key={i} className="skeleton-row" />
      ))}
    </div>
  );
}

function EmptyState() {
  const phone = usePhone();
  return (
    <div className="empty">
      <p className="strong">Burada tapşırıq yoxdur.</p>
      <p className="muted small">{phone ? "“+” düyməsi ilə" : "Yuxarıdakı sətirdən"} yenisini əlavə et.</p>
    </div>
  );
}

function headingFor(view: TaskView, category?: Category): { title: string; sub: string } {
  switch (view) {
    case "today":
      return { title: "Bu gün", sub: "" };
    case "upcoming":
      return { title: "Gələcək", sub: "Bu gündən sonrakı son tarixlər" };
    case "completed":
      return { title: "Tamamlananlar", sub: "Son tamamlanan 200 tapşırıq" };
    case "category":
      return { title: category?.name ?? "Kateqoriya", sub: "Açıq tapşırıqlar" };
    default:
      return { title: "Bütün tapşırıqlar", sub: "Bütün açıq tapşırıqlar" };
  }
}

function useDebounced<T>(value: T, ms: number): T {
  const [v, setV] = useState(value);
  useEffect(() => {
    const id = setTimeout(() => setV(value), ms);
    return () => clearTimeout(id);
  }, [value, ms]);
  return v;
}
