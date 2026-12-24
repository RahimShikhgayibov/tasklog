import { useId, useRef } from "react";
import { Link } from "react-router";
import { MoreIcon } from "./Icons";

export interface MenuItem {
  label: string;
  /** A link… */
  to?: string;
  /** …or a button. */
  onClick?: () => void;
  disabled?: boolean;
  title?: string;
}

/** The "…" button and its menu. A native popover: the browser closes it on Esc and on a press outside. */
export function PopoverMenu({ label, className, iconSize, items }: { label: string; className: string; iconSize: number; items: MenuItem[] }) {
  const id = useId();
  const button = useRef<HTMLButtonElement>(null);
  const menu = useRef<HTMLDivElement>(null);

  const place = () => {
    const at = button.current!.getBoundingClientRect();
    menu.current!.style.top = `${at.bottom + window.scrollY + 4}px`;
    menu.current!.style.right = `${document.documentElement.clientWidth - at.right}px`;
  };

  return (
    <>
      <button ref={button} type="button" className={`icon-btn ${className}`} aria-label={label} popoverTarget={id}>
        <MoreIcon size={iconSize} />
      </button>
      <div
        ref={menu}
        id={id}
        popover="auto"
        className="menu"
        onBeforeToggle={(e) => {
          if (e.newState === "open") place();
        }}
      >
        {items.map(({ label: text, to, onClick, disabled, title }) =>
          to ? (
            <Link key={text} to={to}>
              {text}
            </Link>
          ) : (
            <button key={text} type="button" disabled={disabled} title={title} popoverTarget={id} popoverTargetAction="hide" onClick={onClick}>
              {text}
            </button>
          ),
        )}
      </div>
    </>
  );
}
