import type { CSSProperties } from "react";
import type { Area, Task } from "../api/types";
import { formatTime } from "../lib/dates";
import { AreaIcon } from "./AreaIcon";
import { CheckIcon } from "./Icons";

interface Props {
  task: Task;
  top: number;
  area?: Area;
  /** The area's colors. */
  tone: CSSProperties;
  selected: boolean;
  /** On a phone there is no room for the time: it is in the details. */
  phone: boolean;
  onSelect: () => void;
  onToggle: () => void;
}

/** A plan's task of a few minutes in the day grid: can be completed right there. */
export function PlanChip({ task, top, area, tone, selected, phone, onSelect, onToggle }: Props) {
  const done = task.isCompleted;
  const time = formatTime(new Date(task.plannedStart!));
  return (
    <div className={`plan-chip${done ? " done" : ""}${selected ? " selected" : ""}`} style={{ ...tone, top }}>
      <button type="button" className="plan-chip-main" aria-pressed={selected} onClick={onSelect}>
        {area ? <AreaIcon icon={area.icon} size={12} /> : null}
        <span className="plan-chip-title">{task.title}</span>
        <span className={phone ? "sr-only" : "plan-chip-time"}>{time}</span>
      </button>
      {/* Beside the button above, not in it; larger than the circle, for a finger. */}
      <button
        type="button"
        className="plan-chip-check"
        aria-label={`${done ? "Tamamlanmamış" : "Tamamlandı"} kimi işarələ: ${task.title}`}
        onClick={onToggle}
      >
        <span className={done ? "check round checked" : "check round"}>{done ? <CheckIcon size={10} strokeWidth={3.5} /> : null}</span>
      </button>
    </div>
  );
}
