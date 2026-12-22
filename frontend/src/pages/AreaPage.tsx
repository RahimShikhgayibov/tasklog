import { useId, useRef, useState } from "react";
import { Link, Navigate, useParams, useSearchParams } from "react-router";
import { useAreaMutations, useAreas, useTaskMutations, useTasks } from "../api/hooks";
import type { Area, Task } from "../api/types";
import { AreaIcon } from "../components/AreaIcon";
import { BackToAreas } from "../components/BackLink";
import { BottomSheet } from "../components/BottomSheet";
import { ConfirmDialog } from "../components/ConfirmDialog";
import { ErrorBox } from "../components/ErrorBox";
import { CheckIcon, MoreIcon } from "../components/Icons";
import { TaskDetail } from "../components/TaskDetail";
import { areaToday, areaTone } from "../lib/areas";
import { lateLabel, rowTime } from "../lib/today";
import { todayQueries } from "../lib/todayCache";
import { usePhone } from "../lib/usePhone";
import { useOffWhileWaking } from "../lib/waking";

export function AreaPage() {
  const { id } = useParams();
  const phone = usePhone();
  const areas = useAreas();
  const area = areas.data?.find((a) => a.id === id);

  // Taken away, here or on another device. Not while the list is still on its way.
  if (areas.data && !area) return <Navigate to="/areas" replace />;

  return (
    <div className="page">
      {phone ? <BackToAreas /> : null}
      {area ? (
        <AreaBody key={area.id} area={area} phone={phone} />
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

function AreaBody({ area, phone }: { area: Area; phone: boolean }) {
  const [params, setParams] = useSearchParams();
  const selectedId = params.get("task");
  const select = (id: string | null) => {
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

  const { complete, reopen } = useTaskMutations();
  const toggle = (t: Task) => {
    complete.reset();
    reopen.reset();
    (t.isCompleted ? reopen : complete).mutate(t.id);
  };
  const saveError = complete.error ?? reopen.error;

  const detail = selectedId ? <TaskDetail taskId={selectedId} onClose={() => select(null)} /> : null;

  return (
    <div className="stack-20" style={areaTone(area.color)}>
      <header className="area-header">
        <span className="area-badge lg">
          <AreaIcon icon={area.icon} size={22} />
        </span>
        <div className="grow">
          <h1 className="area-title">{area.name}</h1>
          <p className="area-summary">
            {loading || loadError ? null : total > 0 ? `bu gün ${done}/${total} edildi` : "bu gün iş yoxdur"}
          </p>
        </div>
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
                      now={now}
                      selected={t.id === selectedId}
                      onSelect={() => select(t.id === selectedId ? null : t.id)}
                      onToggle={() => toggle(t)}
                    />
                  ))}
            </section>
          )}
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
  now: Date;
  selected: boolean;
  onSelect: () => void;
  onToggle: () => void;
}

function AreaRow({ task, now, selected, onSelect, onToggle }: RowProps) {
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
        {/* A plan block's start only: the column has room for one time. */}
        <span className="area-row-time">{rowTime(task, true, now).slice(0, 5)}</span>
        <span className="area-row-title">{task.title}</span>
        <span className="area-row-meta">{lateLabel(task, now)}</span>
      </button>
    </div>
  );
}

function AreaMenu({ area }: { area: Area }) {
  const id = useId();
  const button = useRef<HTMLButtonElement>(null);
  const menu = useRef<HTMLDivElement>(null);
  const [asking, setAsking] = useState(false);
  const { remove } = useAreaMutations();
  const off = useOffWhileWaking();

  // A native popover: the browser closes it on Esc and on a press outside.
  const place = () => {
    const at = button.current!.getBoundingClientRect();
    menu.current!.style.top = `${at.bottom + window.scrollY + 4}px`;
    menu.current!.style.right = `${document.documentElement.clientWidth - at.right}px`;
  };

  return (
    <>
      <button ref={button} type="button" className="icon-btn area-menu-btn" aria-label="Sahə menyusu" popoverTarget={id}>
        <MoreIcon size={20} />
      </button>
      <div
        ref={menu}
        id={id}
        popover="auto"
        className="area-menu"
        onBeforeToggle={(e) => {
          if (e.newState === "open") place();
        }}
      >
        <Link to={`/category/${area.categoryId}`}>Kateqoriya kimi bax</Link>
        <button type="button" {...off} popoverTarget={id} popoverTargetAction="hide" onClick={() => setAsking(true)}>
          Sahə olmaqdan çıxar
        </button>
      </div>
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
