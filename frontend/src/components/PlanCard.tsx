import { Link } from "react-router";
import type { Plan } from "../api/types";
import { kindText, lengthText, nextText, restText, scheduleText } from "../lib/plans";
import { useOffWhileWaking } from "../lib/waking";
import { ClockIcon } from "./Icons";
import { PlanCells, PlanProgress } from "./PlanCells";
import { PlanMenu, planPath, usePlanActions } from "./PlanMenu";

/** A course on its area's page, or a plan that has ended. A press anywhere but on the menu opens its detail. */
export function PlanCard({ plan, selected = false }: { plan: Plan; selected?: boolean }) {
  const actions = usePlanActions(plan);
  const off = useOffWhileWaking();
  const course = plan.kind === "Course";
  const { done, missed } = plan.stats;
  const next = nextText(plan);

  return (
    <article className={`plan-card${selected ? " selected" : ""}${plan.status === "Paused" ? " paused" : ""}`}>
      <div className="plan-card-head">
        <h3 className="plan-card-title">
          <Link to={planPath(plan)} title={plan.title}>
            {plan.title}
          </Link>
        </h3>
        <span className="pill plan-pill">{kindText(plan)}</span>
        {plan.status === "Paused" ? <span className="plan-paused">Fasilədə</span> : null}
        {plan.status === "Finished" ? (
          <button type="button" className="plan-remove" {...off} onClick={actions.askRemove}>
            Sil
          </button>
        ) : (
          <PlanMenu plan={plan} actions={actions} />
        )}
      </div>
      <p className="plan-schedule">
        <ClockIcon size={14} /> {scheduleText(plan)}
      </p>
      <div className="plan-numbers">
        <span>
          <strong>{done}</strong>
          <span className="plan-of">{course ? `/${lengthText(plan)}` : " dəfə edildi"}</span>
        </span>
        <span className="plan-rest">{restText(plan)}</span>
      </div>
      {course ? <PlanProgress done={done} length={plan.length!} /> : null}
      {course ? <PlanCells cells={plan.strip ?? []} className="plan-strip" /> : null}
      {missed > 0 || next ? (
        <p className="plan-foot">
          {missed > 0 ? <span className="plan-missed">{missed} buraxılıb</span> : null}
          {next ? <span>{next}</span> : null}
        </p>
      ) : null}
      {actions.error ? (
        <p className="form-error" role="alert">
          {actions.error}
        </p>
      ) : null}
      {actions.dialog}
    </article>
  );
}
