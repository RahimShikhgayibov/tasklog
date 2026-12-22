import type { ComponentType } from "react";
import { NavLink } from "react-router";
import { CalendarIcon, GridIcon, InboxIcon, JournalIcon, SunIcon } from "./Icons";

const TABS: { to: string; label: string; Icon: ComponentType<{ size?: number }>; withPagesUnder?: boolean }[] = [
  { to: "/", label: "Bu gün", Icon: SunIcon },
  { to: "/upcoming", label: "Gələcək", Icon: CalendarIcon },
  { to: "/areas", label: "Sahələr", Icon: GridIcon, withPagesUnder: true },
  { to: "/all", label: "Hamısı", Icon: InboxIcon },
  { to: "/log", label: "Jurnal", Icon: JournalIcon },
];

/** The phone's navigation, at the bottom of the screen (the sidebar on desktop). */
export function TabBar() {
  return (
    <nav className="tab-bar" aria-label="Əsas menyu">
      {TABS.map(({ to, label, Icon, withPagesUnder }) => (
        <NavLink key={to} to={to} end={!withPagesUnder} className={({ isActive }) => (isActive ? "tab active" : "tab")}>
          <Icon size={20} />
          {label}
        </NavLink>
      ))}
    </nav>
  );
}
