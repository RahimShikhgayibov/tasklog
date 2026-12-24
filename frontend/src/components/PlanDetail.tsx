import { useState } from "react";
import { Link, Navigate } from "react-router";
import { usePlan } from "../api/hooks";
import { ApiError } from "../api/client";
import type { Area, Plan } from "../api/types";
import { calendarView, cellName, courseUnit, detailText, missText, scheduleText, WEEKDAYS } from "../lib/plans";
import { useOffWhileWaking } from "../lib/waking";
import { AreaIcon } from "./AreaIcon";
import { ErrorBox } from "./ErrorBox";
import { ChevronLeftIcon, ChevronRightIcon, CloseIcon } from "./Icons";
import { PlanProgress } from "./PlanCells";
import { PlanMenu, planPath, usePlanActions } from "./PlanMenu";

interface Props {
  area: Area;
  planId: string;
  /** The plan from the area's list, shown until its days are loaded. */
  listed: Plan | undefined;
  phone: boolean;
  onClose: () => void;
}

/** A plan with its calendar: a page on a phone, a panel beside the area otherwise. */
export function PlanDetail({ area, planId, listed, phone, onClose }: Props) {
  const { data, error } = usePlan(planId);
  const plan = data ?? listed;
  const Frame = phone ? "div" : "aside";

  // Taken away on another device, or an address of another area.
  if ((error instanceof ApiError && error.status === 404) || (plan && plan.areaId !== area.id)) return <Navigate to={`/areas/${area.id}`} replace />;

  return (
    <Frame className={phone ? "plan-detail stack-16" : "plan-detail detail card"} aria-label={phone ? undefined : "Plan detalları"}>
      {plan ? (
        <DetailBody key={plan.id} area={area} plan={plan} phone={phone} onClose={onClose} />
      ) : error ? (
        <ErrorBox message={error.message} />
      ) : (
        <p className="muted" role="status">
          Yüklənir…
        </p>
      )}
    </Frame>
  );
}

function DetailBody({ area, plan, phone, onClose }: { area: Area; plan: Plan; phone: boolean; onClose: () => void }) {
  const actions = usePlanActions(plan, onClose);
  const off = useOffWhileWaking();
  const { done, missed, remaining, streak } = plan.stats;
  const course = plan.kind === "Course";
  const finished = plan.status === "Finished";

  return (
    <>
      <div className="plan-detail-bar">
        {phone ? (
          <Link to={`/areas/${area.id}`} className="text-link">
            <ChevronLeftIcon size={16} /> {area.name}
          </Link>
        ) : null}
        <span className="grow" />
        {finished ? null : (
          <>
            <Link to={`${planPath(plan)}/edit`} className="text-link">
              Redaktə
            </Link>
            <PlanMenu plan={plan} actions={actions} />
          </>
        )}
        {phone ? null : (
          <button type="button" className="icon-btn" aria-label="Detalları bağla" onClick={onClose}>
            <CloseIcon />
          </button>
        )}
      </div>

      <header className="plan-detail-head">
        <span className="area-badge md">
          <AreaIcon icon={area.icon} size={20} />
        </span>
        <div className="grow">
          <h2 className="plan-detail-title">{plan.title}</h2>
          <p className="muted small">
            {detailText(plan)}
            {plan.status === "Paused" ? " · fasilədə" : finished ? " · bitib" : ""}
          </p>
        </div>
      </header>

      <div className="stack-8">
        <p className="plan-big">
          <strong>{course ? done : streak}</strong> {course ? `/ ${plan.length} ${courseUnit(plan.schedule)} edildi` : "gün seriya"}
        </p>
        {course ? <PlanProgress done={done} length={plan.length!} /> : null}
      </div>

      <dl className="plan-stats">
        <Stat value={done} label="edildi" />
        <Stat value={missed} label="buraxıldı" className="missed" />
        <Stat value={course ? remaining : streak} label={course ? "qalıb" : "seriya"} />
      </dl>

      <PlanCalendar plan={plan} />

      <dl className="plan-params">
        <div>
          <dt>Nə vaxt</dt>
          <dd>{scheduleText(plan)}</dd>
        </div>
        <div>
          <dt>Buraxılanda</dt>
          <dd>{missText(plan)}</dd>
        </div>
      </dl>

      {actions.error ? (
        <p className="form-error" role="alert">
          {actions.error}
        </p>
      ) : null}
      <div className="plan-actions">
        {finished ? (
          <button type="button" className="plan-end" {...off} onClick={actions.askRemove}>
            Sil
          </button>
        ) : (
          <>
            <button type="button" className="plan-pause" title={off.title} disabled={off.disabled || actions.pause.pending} onClick={actions.pause.run}>
              {actions.pause.label}
            </button>
            <button type="button" className="plan-end" {...off} onClick={actions.askFinish}>
              Planı bitir
            </button>
          </>
        )}
      </div>
      {actions.dialog}
    </>
  );
}

const Stat = ({ value, label, className }: { value: number | null; label: string; className?: string }) => (
  <div className={className}>
    <dt>{label}</dt>
    <dd>{value}</dd>
  </div>
);

function PlanCalendar({ plan }: { plan: Plan }) {
  const [month, setMonth] = useState(0);
  const { title, days, paging } = calendarView(plan, month);

  return (
    <section className="plan-calendar" aria-label="Təqvim">
      <div className="plan-calendar-head">
        <h3 aria-live="polite">{title}</h3>
        {paging ? (
          <>
            <button type="button" className="icon-btn" aria-label="Əvvəlki ay" disabled={!paging.back} onClick={() => setMonth(month - 1)}>
              <ChevronLeftIcon size={18} />
            </button>
            <button type="button" className="icon-btn" aria-label="Növbəti ay" disabled={!paging.forward} onClick={() => setMonth(month + 1)}>
              <ChevronRightIcon size={18} />
            </button>
          </>
        ) : null}
      </div>
      <div className="plan-days" aria-hidden="true">
        {WEEKDAYS.map((d) => (
          <span key={d} className="plan-weekday">
            {d}
          </span>
        ))}
      </div>
      {/* The days come a moment after the plan itself. */}
      <div className="plan-days" role="list" aria-busy={!plan.days}>
        {days.map(({ key, day, cell }) => (
          <span key={key} role="listitem" className={`plan-day ${cell}`} aria-label={`${day}, ${cellName(cell)}`}>
            {day}
          </span>
        ))}
      </div>
      <p className="plan-legend" aria-hidden="true">
        {(["done", "missed", "today", "upcoming"] as const).map((cell) => (
          <span key={cell}>
            <span className={`cell ${cell}`} /> {cellName(cell)}
          </span>
        ))}
      </p>
    </section>
  );
}
