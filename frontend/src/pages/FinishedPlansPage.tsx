import { Link, Navigate, useParams } from "react-router";
import { useAreas, usePlans } from "../api/hooks";
import type { Plan } from "../api/types";
import { ErrorBox } from "../components/ErrorBox";
import { ChevronLeftIcon } from "../components/Icons";
import { PlanCard } from "../components/PlanCard";
import { areaTone } from "../lib/areas";

/** "Bitmiş planlar" of one area. Routines too: an area with any plan cannot be taken away. */
export function FinishedPlansPage() {
  const { id } = useParams();
  const areas = useAreas();
  const area = areas.data?.find((a) => a.id === id);
  const plans = usePlans(id);
  if (areas.data && !area) return <Navigate to="/areas" replace />;

  const ended = (p: Plan) => p.finishedAt ?? "";
  const finished = plans.data
    ?.filter((p) => p.status === "Finished")
    .sort((a, b) => ended(b).localeCompare(ended(a)));
  const error = areas.error ?? plans.error;

  return (
    <div className="page" style={area && areaTone(area.color)}>
      <Link to={`/areas/${id}`} className="text-link back-link">
        <ChevronLeftIcon size={16} /> {area?.name ?? "Sahə"}
      </Link>
      <h1 className="area-title">Bitmiş planlar</h1>
      {error ? <ErrorBox message={error.message} /> : null}
      {!finished && !error ? (
        <p className="muted" role="status">
          Yüklənir…
        </p>
      ) : null}
      {finished?.length === 0 ? <p className="muted">Bitmiş plan yoxdur.</p> : null}
      {finished?.length ? (
        <div className="plan-cards">
          {finished.map((p) => (
            <PlanCard key={p.id} plan={p} />
          ))}
        </div>
      ) : null}
    </div>
  );
}
