import { useCallback, useEffect, useRef, useState, type PointerEvent as ReactPointerEvent, type RefObject } from "react";
import { flushSync } from "react-dom";
import type { Task } from "../api/types";
import { dropLabel, dropTarget, edgeScroll, gridHours, startAt, type DropTarget, type Timed } from "./dayGrid";

/** Moving the pointer less than this (px) is a click. */
const CLICK_PX = 4;
/** The dragged copy is not wider than this, so the place under it can be seen. */
const COPY_WIDTH = 260;
/** A dropped block is in the grid well before this; only then may the grid get shorter again. */
const SETTLE_MS = 100;

interface Options {
  /** Everything in the grid: with the drag itself, decides which hours it shows. */
  planned: Timed[];
  meetings: Timed[];
  /** How long the task's block will be, in minutes. */
  lengthOf: (task: Task) => number;
  onDrop: (task: Task, target: DropTarget) => void;
}

export interface PlanDrag {
  /** The grid's full-height element; its parent scrolls. */
  gridRef: RefObject<HTMLDivElement | null>;
  /** The task being dragged. */
  movingId: string | null;
  /** Where it would land; null while the pointer is outside the grid. */
  target: DropTarget | null;
  /** onPointerDown of whatever can be dragged. */
  grab: (e: ReactPointerEvent<HTMLElement>, task: Task) => void;
}

/**
 * Dragging a task into the day grid, or a block within it, with the mouse or
 * a touchpad. A finger scrolls instead. The dragged copy and its label are
 * moved directly, without React: only a new target redraws the grid.
 */
export function usePlanDrag(options: Options): PlanDrag {
  const gridRef = useRef<HTMLDivElement>(null);
  const [moving, setMoving] = useState<{ id: string; target: DropTarget | null } | null>(null);
  const latest = useRef(options);
  useEffect(() => {
    latest.current = options;
  });
  const stopDrag = useRef<(() => void) | null>(null);
  useEffect(() => () => stopDrag.current?.(), []);

  const grab = useCallback((down: ReactPointerEvent<HTMLElement>, task: Task) => {
    if (down.button !== 0 || down.pointerType === "touch") return;
    stopDrag.current?.();

    const source = down.currentTarget;
    const box = source.getBoundingClientRect();
    const from = { x: down.clientX, y: down.clientY };
    const inside = { x: Math.min(from.x - box.left, COPY_WIDTH - 24), y: from.y - box.top };
    const length = latest.current.lengthOf(task);

    let pointer = from;
    let target: DropTarget | null = null;
    let layer: { root: HTMLElement; label: HTMLElement } | null = null; // there once it is a drag
    let cancelled = false; // Esc: only waits for the button to be released
    let shown = false; // the first target is always shown
    let frame = 0;

    const lift = () => {
      const root = document.createElement("div");
      root.className = "drag-layer";
      root.setAttribute("aria-hidden", "true");
      const label = document.createElement("span");
      label.className = "drag-label";
      const copy = source.cloneNode(true) as HTMLElement;
      copy.classList.add("drag-copy");
      copy.style.width = `${Math.min(box.width, COPY_WIDTH)}px`;
      copy.style.height = `${box.height}px`;
      root.append(label, copy);
      document.body.append(root);
      document.documentElement.classList.add("dragging");
      layer = { root, label };
      // The grid shows more hours from now on: measured by the first update already.
      flushSync(() => setMoving({ id: task.id, target: null }));
      frame = requestAnimationFrame((t) => scroll(t, t));
    };

    const update = () => {
      if (!layer || !gridRef.current) return;
      layer.root.style.transform = `translate(${pointer.x - inside.x}px, ${pointer.y - inside.y}px)`;

      const view = gridRef.current.parentElement!.getBoundingClientRect();
      const over = pointer.x >= view.left && pointer.x <= view.right && pointer.y >= view.top && pointer.y <= view.bottom;
      let next: DropTarget | null = null;
      if (over) {
        const { planned, meetings } = latest.current;
        const top = pointer.y - inside.y - gridRef.current.getBoundingClientRect().top;
        next = dropTarget(startAt(top, length, gridHours([...planned, ...meetings], true)), length, meetings);
      }
      if (next?.start === target?.start && next?.overMeeting === target?.overMeeting && shown) return;
      shown = true;
      target = next;
      layer.label.textContent = target ? dropLabel(target) : "";
      layer.label.classList.toggle("warn", target?.overMeeting ?? false);
      setMoving({ id: task.id, target });
    };

    const scroll = (now: number, before: number) => {
      const scroller = gridRef.current?.parentElement;
      if (scroller && target) {
        const view = scroller.getBoundingClientRect();
        const speed = edgeScroll(pointer.y, view.top, view.bottom);
        // At least a pixel: scrollTop may drop the fraction.
        if (speed) scroller.scrollTop += Math.sign(speed) * Math.max(1, (Math.abs(speed) * (now - before)) / 1000);
      }
      update(); // also after a turn of the wheel
      frame = requestAnimationFrame((t) => scroll(t, now));
    };

    const putDown = (landed: DropTarget | null = null) => {
      cancelAnimationFrame(frame);
      layer?.root.remove();
      layer = null;
      document.documentElement.classList.remove("dragging");
      if (!landed) return setMoving(null);
      const last = { id: task.id, target: landed };
      setMoving(last);
      setTimeout(() => setMoving((now) => (now === last ? null : now)), SETTLE_MS);
    };

    const onMove = (e: PointerEvent) => {
      pointer = { x: e.clientX, y: e.clientY };
      if (cancelled) return;
      if (!layer) {
        if (Math.hypot(pointer.x - from.x, pointer.y - from.y) < CLICK_PX) return;
        lift();
      }
      update();
    };
    const onUp = (e: PointerEvent) => {
      const dragged = layer !== null;
      if (dragged) onMove(e);
      const landed = dragged ? target : null;
      stop(landed);
      if (!dragged && !cancelled) return; // a click: opens the details
      ignoreNextClick();
      if (landed) latest.current.onDrop(task, landed);
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== "Escape" || !layer) return;
      e.preventDefault();
      cancelled = true;
      putDown();
    };
    // The browser took the pointer away, or the card is gone after a refresh.
    const giveUp = () => stop(null);
    const stop = (landed: DropTarget | null) => {
      putDown(landed);
      source.removeEventListener("pointermove", onMove);
      source.removeEventListener("pointerup", onUp);
      source.removeEventListener("pointercancel", giveUp);
      source.removeEventListener("lostpointercapture", giveUp);
      window.removeEventListener("keydown", onKey, true);
      stopDrag.current = null;
    };

    source.setPointerCapture(down.pointerId);
    source.addEventListener("pointermove", onMove);
    source.addEventListener("pointerup", onUp);
    source.addEventListener("pointercancel", giveUp);
    source.addEventListener("lostpointercapture", giveUp);
    window.addEventListener("keydown", onKey, true);
    stopDrag.current = giveUp;
  }, []);

  return { gridRef, movingId: moving?.id ?? null, target: moving?.target ?? null, grab };
}

/** Releasing the button after a drag also clicks what was dragged. */
function ignoreNextClick() {
  const ignore = (e: MouseEvent) => {
    e.stopPropagation();
    e.preventDefault();
  };
  window.addEventListener("click", ignore, { capture: true, once: true });
  setTimeout(() => window.removeEventListener("click", ignore, true), 0);
}
