import { useEffect, useLayoutEffect, useRef, useState, type PointerEvent, type ReactNode, type RefObject } from "react";

/** Dragging the handle down this far (px) closes the sheet. */
const CLOSE_AFTER = 80;

interface Props {
  /** Read out by screen readers when the sheet opens. */
  label: string;
  onClose: () => void;
  /** Focused on opening (e.g. an input, so the keyboard comes up); without it, the sheet itself. */
  initialFocus?: RefObject<HTMLElement | null>;
  children: ReactNode;
}

/**
 * A panel from the bottom of the screen, for phones. It is a native modal
 * <dialog>: the browser keeps the focus inside, makes the page behind inert,
 * and gives the focus back to the element that had it. Rendered = open.
 */
export function BottomSheet({ label, onClose, initialFocus, children }: Props) {
  const ref = useRef<HTMLDialogElement>(null);
  const [drag, setDrag] = useState<number | null>(null);
  const start = useRef(0);
  const dragged = useRef(false);

  // A layout effect runs inside the tap that opened the sheet; phones bring up
  // the keyboard only for a focus made there.
  useLayoutEffect(() => {
    const dialog = ref.current!;
    dialog.showModal();
    (initialFocus?.current ?? dialog).focus();
    document.documentElement.classList.add("sheet-open"); // the page behind does not scroll
    return () => {
      document.documentElement.classList.remove("sheet-open");
      dialog.close();
    };
  }, [initialFocus]);

  // The on-screen keyboard covers the bottom of the page: lift the sheet above it.
  useEffect(() => {
    const view = window.visualViewport;
    if (!view) return;
    const lift = () => {
      const keyboard = Math.max(0, window.innerHeight - view.height - view.offsetTop);
      ref.current?.style.setProperty("--keyboard", `${keyboard}px`);
    };
    lift();
    view.addEventListener("resize", lift);
    view.addEventListener("scroll", lift);
    return () => {
      view.removeEventListener("resize", lift);
      view.removeEventListener("scroll", lift);
    };
  }, []);

  const close = () => {
    // Fields save on blur; once the sheet is being removed that event no longer arrives.
    if (document.activeElement instanceof HTMLElement) document.activeElement.blur();
    onClose();
  };

  const onDown = (e: PointerEvent<HTMLButtonElement>) => {
    e.currentTarget.setPointerCapture(e.pointerId);
    start.current = e.clientY;
    dragged.current = false;
    setDrag(0);
  };
  const onMove = (e: PointerEvent) => {
    if (drag === null) return;
    const distance = Math.max(0, e.clientY - start.current);
    if (distance > 5) dragged.current = true;
    setDrag(distance);
  };
  const onUp = () => {
    if (drag !== null && drag > CLOSE_AFTER) close();
    setDrag(null);
  };

  return (
    <dialog
      ref={ref}
      className="sheet"
      role="dialog"
      aria-modal="true"
      aria-label={label}
      tabIndex={-1}
      style={drag ? { transform: `translateY(${drag}px)` } : undefined}
      // Esc.
      onCancel={(e) => {
        e.preventDefault();
        close();
      }}
      // The browser may close it without asking (a second Esc).
      onClose={() => {
        if (!ref.current?.open) onClose();
      }}
      // The content fills the dialog, so only a tap on the overlay hits the dialog itself.
      onClick={(e) => {
        if (e.target === e.currentTarget) close();
      }}
    >
      <button
        type="button"
        className="sheet-handle"
        aria-label="Bağla"
        onPointerDown={onDown}
        onPointerMove={onMove}
        onPointerUp={onUp}
        onPointerCancel={() => setDrag(null)}
        // A tap closes too; the end of a short drag does not.
        onClick={() => {
          if (!dragged.current) close();
          dragged.current = false;
        }}
      />
      <div className="sheet-body">{children}</div>
    </dialog>
  );
}
