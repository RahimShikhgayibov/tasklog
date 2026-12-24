import { useCallback, useState } from "react";
import { Link, Navigate, useLocation, useNavigate, useParams, useSearchParams } from "react-router";
import { useAreaMutations, useAreas, usePlans, useTaskMutations, useTasks } from "../api/hooks";
import type { Area, Plan, Task } from "../api/types";
import { AreaIcon } from "../components/AreaIcon";
import { BackToAreas } from "../components/BackLink";
import { BottomSheet } from "../components/BottomSheet";
import { ConfirmDialog } from "../components/ConfirmDialog";
import { ErrorBox } from "../components/ErrorBox";
import { CheckIcon, ChevronRightIcon, PlusIcon } from "../components/Icons";
import { PlanCard } from "../components/PlanCard";
import { PlanDetail } from "../components/PlanDetail";
import { PlanForm } from "../components/PlanForm";
import { planPath } from "../components/PlanMenu";
import { PopoverMenu } from "../components/PopoverMenu";
import { Routines } from "../components/Routines";
import { TaskDetail } from "../components/TaskDetail";
import { areaRowTime, areaToday, areaTone } from "../lib/areas";
import { areaSummary, currentCourses, currentRoutines, planMeta, planRoute } from "../lib/plans";
import { lateLabel } from "../lib/today";
import { todayQueries } from "../lib/todayCache";
import { usePhone } from "../lib/usePhone";
import { useOffWhileWaking } from "../lib/waking";

export function AreaPage() {
  const { id } = useParams();
  const { planId, form } = planRoute(useLocation().pathname);
  const phone = usePhone();
  const areas = useAreas();
  const area = areas.data?.find((a) => a.id === id);

  // Taken away, here or on another device. Not while the list is still on its way.
  if (areas.data && !area) return <Navigate to="/areas" replace />;

  return (
    <div className="page">
      {phone && !planId ? <BackToAreas /> : null}
      {area ? (
        <>
          {phone && planId ? <PlanPage key={planId} area={area} planId={planId} /> : <AreaBody key={area.id} area={area} phone={phone} planId={planId} />}
          {form ? <PlanFormRoute area={area} planId={planId} /> : null}
        </>
      ) : areas.error ? (
        <ErrorBox message={areas.error.message} />
      ) : (
        <section className="area-today">
          <RowSkeletons />
        </section>
      )}
    </div>
  );
}

/** On a phone a plan has the whole page. */
function PlanPage({ area, planId }: { area: Area; planId: string }) {
  const navigate = useNavigate();
  const listed = usePlans(area.id).data?.find((p) => p.id === planId);
  return (
    <div style={areaTone(area.color)}>
      <PlanDetail area={area} planId={planId} listed={listed} phone onClose={() => navigate(`/areas/${area.id}`, { replace: true })} />
    </div>
  );
}

/** Its address is replaced on the way out, so "back" does not open the form again. */
function PlanFormRoute({ area, planId }: { area: Area; planId?: string }) {
  const navigate = useNavigate();
  const back = planId ? planPath({ id: planId, areaId: area.id }) : `/areas/${area.id}`;
  const close = useCallback(() => void navigate(back, { replace: true }), [navigate, back]);
  return (
    <PlanForm
      area={area}
      planId={planId}
      onClose={close}
      onSaved={(plan) => void navigate(planId ? back : `/areas/${plan.areaId}`, { replace: true })}
    />
  );
}

function AreaBody({ area, phone, planId }: { area: Area; phone: boolean; planId?: string }) {
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const selectedId = params.get("task");
  const select = (id: string | null) => {
    // One thing at a time beside the area: a task takes the plan's place.
    if (planId && id) return void navigate({ pathname: `/areas/${area.id}`, search: `?task=${id}` });
    const next = new URLSearchParams(params);
    if (id) next.set("task", id);
    else next.delete("task");
    setParams(next, { replace: true });
  };

  // The same two lists as "Bu gün", of this category only.
  const now = new Date();
  const queries = todayQueries(now);
  const open = useTasks({ ...queries.open, categoryId: area.categoryId });
  const doneToday = useTasks({ ...queries.done, categoryId: area.categoryId });
  const loading = open.isPending || doneToday.isPending;
  const loadError = open.error ?? doneToday.error;
  const { rows, done, total } = areaToday([...(open.data ?? []), ...(doneToday.data ?? [])], now);

  const plans = usePlans(area.id);
  const planList = plans.data ?? [];

  const { complete, reopen } = useTaskMutations();
  const toggle = (t: Task) => {
    complete.reset();
    reopen.reset();
    (t.isCompleted ? reopen : complete).mutate(t.id);
  };
  const saveError = complete.error ?? reopen.error;

  const detail = planId ? (
    <PlanDetail
      key={planId}
      area={area}
      planId={planId}
      listed={planList.find((p) => p.id === planId)}
      phone={false}
      onClose={() => navigate(`/areas/${area.id}`)}
    />
  ) : selectedId ? (
    <TaskDetail taskId={selectedId} onClose={() => select(null)} />
  ) : null;

  return (
    <div className="stack-20" style={areaTone(area.color)}>
      <header className="area-header">
        <span className="area-badge lg">
          <AreaIcon icon={area.icon} size={22} />
        </span>
        <div className="grow">
          <h1 className="area-title">{area.name}</h1>
          <p className="area-summary">
            {loading || loadError || plans.isPending ? null : areaSummary(planList, { done, total })}
          </p>
        </div>
        <NewPlanLink area={area} />
        <AreaMenu area={area} />
      </header>

      <div className="split area-split">
        <div className="list-col">
          {loadError ? <ErrorBox message={loadError.message} /> : null}
          {saveError ? (
            <p className="form-error" role="alert">
              Dəyişiklik saxlanmadı: {saveError.message}
            </p>
          ) : null}
          {loadError ? null : (
            <section className="area-today" aria-labelledby="area-today">
              <div className="area-today-head">
                <h2 id="area-today">Bu gün</h2>
                {total > 0 ? (
                  <span>
                    {done} / {total}
                    {phone ? null : " · hamısı \"Bu gün\"də də var"}
                  </span>
                ) : null}
              </div>
              {loading ? <RowSkeletons /> : null}
              {!loading && rows.length === 0 ? <p className="area-empty">Bu gün bu sahədə iş yoxdur.</p> : null}
              {loading
                ? null
                : rows.map((t) => (
                    <AreaRow
                      key={t.id}
                      task={t}
                      meta={planMeta(t, planList) ?? lateLabel(t, now)}
                      now={now}
                      selected={t.id === selectedId}
                      onSelect={() => select(t.id === selectedId ? null : t.id)}
                      onToggle={() => toggle(t)}
                    />
                  ))}
            </section>
          )}
          {plans.error ? <ErrorBox message={plans.error.message} /> : null}
          {plans.data ? (
            <>
              <Courses area={area} plans={plans.data} selectedId={planId} phone={phone} />
              <Routines routines={currentRoutines(plans.data)} selectedId={planId} />
            </>
          ) : null}
        </div>
        {phone ? null : detail}
      </div>

      {phone && detail ? (
        <BottomSheet label="Tapşırıq detalları" onClose={() => select(null)}>
          {detail}
        </BottomSheet>
      ) : null}
    </div>
  );
}

interface RowProps {
  task: Task;
  /** At the end of the row; null = nothing. */
  meta: string | null;
  now: Date;
  selected: boolean;
  onSelect: () => void;
  onToggle: () => void;
}

function AreaRow({ task, meta, now, selected, onSelect, onToggle }: RowProps) {
  const done = task.isCompleted;
  return (
    <div className={`area-row${done ? " done" : ""}${selected ? " selected" : ""}`}>
      <button
        type="button"
        className="check-hit"
        aria-label={done ? "Tamamlanmamış kimi işarələ" : "Tamamlandı kimi işarələ"}
        onClick={onToggle}
      >
        <span className={done ? "check round checked" : "check round"}>{done ? <CheckIcon size={12} strokeWidth={3} /> : null}</span>
      </button>
      <button type="button" className="area-row-main" onClick={onSelect} aria-pressed={selected}>
        <span className="area-row-time">{areaRowTime(task, now)}</span>
        <span className="area-row-title">{task.title}</span>
        <span className="area-row-meta">{meta}</span>
      </button>
    </div>
  );
}

function AreaMenu({ area }: { area: Area }) {
  const [asking, setAsking] = useState(false);
  const { remove } = useAreaMutations();
  const off = useOffWhileWaking();

  return (
    <>
      <PopoverMenu
        label="Sahə menyusu"
        className="area-menu-btn"
        iconSize={20}
        items={[
          { label: "Kateqoriya kimi bax", to: `/category/${area.categoryId}` },
          { label: "Sahə olmaqdan çıxar", onClick: () => setAsking(true), ...off },
        ]}
      />
      {asking ? (
        <ConfirmDialog
          text={`"${area.name}" adi kateqoriyaya çevriləcək. İşlər yerində qalır.`}
          confirmLabel="Çıxar"
          pending={remove.isPending}
          error={remove.error?.message}
          // Once it is gone from the list, the page goes to "Sahələr" by itself.
          onConfirm={() => remove.mutate(area.id)}
          onClose={() => {
            remove.reset();
            setAsking(false);
          }}
        />
      ) : null}
    </>
  );
}

/** The courses that have not ended, as cards. */
function Courses({ area, plans, selectedId, phone }: { area: Area; plans: Plan[]; selectedId?: string; phone: boolean }) {
  const courses = currentCourses(plans);
  return (
    <section className="stack-12" aria-labelledby="area-plans">
      <div className="plans-head">
        <h2 id="area-plans">Planlar</h2>
        <Link to={`/areas/${area.id}/finished`} className="text-link">
          {phone ? "Bitmiş" : "Bitmiş planlar"} <ChevronRightIcon size={14} />
        </Link>
      </div>
      {courses.length > 0 ? (
        <div className="plan-cards">
          {courses.map((p) => (
            <PlanCard key={p.id} plan={p} selected={p.id === selectedId} />
          ))}
        </div>
      ) : (
        <div className="empty">
          <p className="muted">Bu sahədə hələ plan yoxdur</p>
          <NewPlanLink area={area} />
        </div>
      )}
    </section>
  );
}

const NewPlanLink = ({ area }: { area: Area }) => (
  <Link to={`/areas/${area.id}/plans/new`} className="new-plan">
    <PlusIcon size={16} /> Yeni plan
  </Link>
);

function RowSkeletons() {
  return (
    <div role="status">
      <span className="sr-only">Yüklənir…</span>
      {Array.from({ length: 5 }, (_, i) => (
        <div key={i} className="skeleton-row" />
      ))}
    </div>
  );
}
