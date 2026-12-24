import { useState, type FormEvent } from "react";
import type { useTaskMutations } from "../api/hooks";
import type { Task } from "../api/types";
import { formatTime, todayPlanRange } from "../lib/dates";
import { blockAt } from "../lib/dayGrid";
import { CalendarIcon, LockIcon } from "./Icons";

type Mutations = Pick<ReturnType<typeof useTaskMutations>, "place" | "setLock" | "setBlock">;

/** The task's time in today's plan, with the lock and "Saatı dəyiş"; without one, "Plana qoy". */
export function TimeCard({ task, place, setLock, setBlock }: { task: Task } & Mutations) {
  const range = todayPlanRange(task);
  const [editing, setEditing] = useState(false);
  const error = place.error ?? setLock.error ?? setBlock.error;
  const forget = () => {
    place.reset();
    setLock.reset();
    setBlock.reset();
  };

  return (
    <div className="stack-6">
      {range && editing ? (
        <TimeForm
          start={formatTime(new Date(task.plannedStart!))}
          onClose={() => setEditing(false)}
          onSave={(time) => {
            forget();
            setBlock.mutate({ id: task.id, ...blockAt(task, time) });
          }}
        />
      ) : range ? (
        <div className="time-card">
          <CalendarIcon size={18} />
          <span className="time-card-text">
            <span className="time-card-range">{range}</span>
            <span className="small">{task.isPlanLocked ? "kilidli" : "avtoplan qoydu"}</span>
            <button type="button" className="time-card-change" onClick={() => setEditing(true)}>
              Saatı dəyiş
            </button>
          </span>
          <button
            type="button"
            className="btn btn-outline btn-sm"
            onClick={() => {
              forget();
              setLock.mutate({ id: task.id, locked: !task.isPlanLocked });
            }}
          >
            <LockIcon size={14} /> {task.isPlanLocked ? "Kilidi aç" : "Kilidlə"}
          </button>
        </div>
      ) : (
        <button
          type="button"
          className="btn btn-outline"
          disabled={place.isPending}
          onClick={() => {
            forget();
            place.mutate(task.id);
          }}
        >
          <CalendarIcon size={16} /> Plana qoy
        </button>
      )}
      {error ? (
        <p className="form-error" role="alert">
          {error.message}
        </p>
      ) : null}
    </div>
  );
}

/** Another start today; the length stays, and the server locks the block. */
export function TimeForm({ start, onSave, onClose }: { start: string; onSave: (time: string) => void; onClose: () => void }) {
  const [time, setTime] = useState(start);
  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (time !== start) onSave(time);
    onClose();
  };
  return (
    // A minute between two steps is rounded, so the browser need not refuse it.
    <form className="time-card" noValidate onSubmit={submit}>
      <input
        type="time"
        className="input grow"
        aria-label="Başlama saatı"
        step={300}
        required
        autoFocus
        value={time}
        onChange={(e) => setTime(e.target.value)}
        onKeyDown={(e) => {
          if (e.key !== "Escape") return;
          e.preventDefault(); // only the input closes, not the sheet around it
          onClose();
        }}
      />
      <button type="button" className="btn btn-ghost btn-sm" onClick={onClose}>
        Ləğv et
      </button>
      <button type="submit" className="btn btn-primary btn-sm" disabled={!time}>
        Saxla
      </button>
    </form>
  );
}
