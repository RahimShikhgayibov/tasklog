import { Link } from "react-router";
import { useAreas, useTaskCounts } from "../api/hooks";
import type { Area } from "../api/types";
import { AddArea } from "../components/AddArea";
import { AreaIcon } from "../components/AreaIcon";
import { ErrorBox } from "../components/ErrorBox";
import { ChartIcon, ChevronRightIcon } from "../components/Icons";
import { areaCount, areasSummary, areaTone, type DoneOfTotal } from "../lib/areas";
import { formatLongDate } from "../lib/dates";
import { usePhone } from "../lib/usePhone";

export function AreasPage() {
  const phone = usePhone();
  const now = new Date();
  const areas = useAreas();
  const { data: counts } = useTaskCounts(now);
  const list = areas.data ?? [];
  const summary = areasSummary(list.map((a) => areaCount(a, counts)));

  return (
    <div className="page">
      <header className="page-header areas-header">
        <div>
          <p className="eyebrow">{formatLongDate(now)}</p>
          <h1 className="page-title">Sahələr</h1>
        </div>
        {/* On desktop it is in the sidebar. */}
        {phone ? (
          <Link to="/stats" className="text-link">
            <ChartIcon size={16} /> Statistika
          </Link>
        ) : null}
        {summary ? <p className="areas-summary">{summary}</p> : null}
      </header>

      {areas.error ? <ErrorBox message={areas.error.message} /> : null}
      {areas.isPending ? <CardSkeletons /> : null}
      {areas.data?.length === 0 ? <p className="muted">Hələ sahə yoxdur.</p> : null}
      {list.length > 0 ? (
        <div className="area-cards">
          {list.map((a) => (
            <AreaCard key={a.id} area={a} count={areaCount(a, counts)} />
          ))}
        </div>
      ) : null}
      {areas.data ? (
        <div className="areas-add">
          <AddArea className="btn btn-outline" />
        </div>
      ) : null}
    </div>
  );
}

function AreaCard({ area, count }: { area: Area; count: DoneOfTotal }) {
  return (
    <Link to={`/areas/${area.id}`} className="area-card area-link" style={areaTone(area.color)}>
      <span className="area-badge">
        <AreaIcon icon={area.icon} size={20} />
      </span>
      <span className="area-name">{area.name}</span>
      {count.total > 0 ? (
        <span className="area-count">
          bu gün {count.done}/{count.total}
        </span>
      ) : null}
      <ChevronRightIcon size={16} />
    </Link>
  );
}

function CardSkeletons() {
  return (
    <div className="area-cards" role="status">
      <span className="sr-only">Yüklənir…</span>
      {Array.from({ length: 3 }, (_, i) => (
        <div key={i} className="area-card area-card-skeleton" />
      ))}
    </div>
  );
}
