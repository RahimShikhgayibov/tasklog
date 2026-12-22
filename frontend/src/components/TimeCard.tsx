import type { useTaskMutations } from "../api/hooks";
import type { Task } from "../api/types";
import { todayPlanRange } from "../lib/dates";
import { CalendarIcon, LockIcon } from "./Icons";

type Mutations = Pick<ReturnType<typeof useTaskMutations>, "place" | "setLock">;

/** The task's time in today's plan, with the lock; without one, "Plana qoy". */
export function TimeCard({ task, place, setLock }: { task: Task } & Mutations) {
  const range = todayPlanRange(task);
  const error = place.error ?? setLock.error;

  return (
    <div className="stack-6">
      {range ? (
        <div className="time-card">
          <CalendarIcon size={18} />
          <span className="time-card-text">
            <span className="time-card-range">{range}</span>
            <span className="small">{task.isPlanLocked ? "kilidli" : "avtoplan qoydu"}</span>
          </span>
          <button
            type="button"
            className="btn btn-outline btn-sm"
            onClick={() => {
              place.reset();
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
            setLock.reset();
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
