import { useOffWhileWaking } from "../lib/waking";
import { CalendarIcon } from "./Icons";

interface Props {
  /** "11 iş, təxminən 5 saat 30 dəq"; null when there is nothing the planner could place. */
  summary: string | null;
  planning: boolean;
  onPlan: () => void;
  onSelf: () => void;
}

/** In the middle of the grid while today has no block at all. */
export function PlanEmpty({ summary, planning, onPlan, onSelf }: Props) {
  const off = useOffWhileWaking();
  return (
    <div className="plan-empty">
      <CalendarIcon size={28} />
      <p className="card-title">Bu gün üçün plan yoxdur</p>
      <p className="muted">{summary ?? "Avtomatik planlanacaq iş yoxdur"}</p>
      {summary ? (
        <button type="button" className="btn btn-primary" title={off.title} disabled={off.disabled || planning} onClick={onPlan}>
          {planning ? <span className="spinner" /> : null} Günü planla
        </button>
      ) : null}
      <button type="button" className="link plan-self" onClick={onSelf}>
        Özüm qururam
      </button>
    </div>
  );
}
