import { useLayoutEffect, useRef } from "react";
import type { Meeting } from "../api/types";
import { formatTimeRange } from "../lib/dates";
import { usePhone } from "../lib/usePhone";
import { BottomSheet } from "./BottomSheet";
import { CalendarIcon } from "./Icons";

interface Props {
  meeting: Meeting;
  /** The block that was pressed: the popover opens beside it. */
  anchor: HTMLElement;
  onClose: () => void;
}

/** A meeting's name and time. It is Google's, so there is nothing to edit here. */
export function MeetingInfo({ meeting, anchor, onClose }: Props) {
  const phone = usePhone();
  const text = (
    <>
      <p className="card-title">{meeting.title}</p>
      <p className="mono">{formatTimeRange(meeting.start, meeting.end)}</p>
      <p className="muted small meeting-source">
        <CalendarIcon size={14} /> Google Calendar-dan
      </p>
    </>
  );

  return phone ? (
    <BottomSheet label="Görüş" onClose={onClose}>
      <div className="meeting-info">{text}</div>
    </BottomSheet>
  ) : (
    <Popover anchor={anchor} onClose={onClose}>
      {text}
    </Popover>
  );
}

/** A native popover: the browser closes it on Esc and on a press outside. */
function Popover({ anchor, onClose, children }: Pick<Props, "anchor" | "onClose"> & { children: React.ReactNode }) {
  const ref = useRef<HTMLDivElement>(null);

  useLayoutEffect(() => {
    const box = ref.current!;
    box.showPopover();
    const at = anchor.getBoundingClientRect();
    const below = at.bottom + 6;
    const fits = below + box.offsetHeight <= window.innerHeight - 8;
    box.style.top = `${fits ? below : Math.max(8, at.top - 6 - box.offsetHeight)}px`;
    box.style.left = `${Math.min(at.left, window.innerWidth - box.offsetWidth - 8)}px`;

    // It would stay behind while its block scrolls away.
    const close = () => box.hidePopover();
    window.addEventListener("scroll", close, true);
    return () => window.removeEventListener("scroll", close, true);
  }, [anchor]);

  return (
    <div
      ref={ref}
      popover="auto"
      role="dialog"
      aria-label="Görüş"
      className="meeting-info meeting-popover"
      onToggle={(e) => {
        if (e.newState === "closed") onClose();
      }}
    >
      {children}
    </div>
  );
}
