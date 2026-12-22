import { useEffect, useRef } from "react";
import { NavLink, useLocation } from "react-router";
import type { Category } from "../api/types";

const chip = ({ isActive }: { isActive: boolean }) => (isActive ? "chip active" : "chip");

/**
 * Phone only: the lists that have no tab of their own (completed tasks, each
 * category), as one row of links that scrolls sideways. In the sidebar on desktop.
 */
export function ListChips({ categories }: { categories: Category[] }) {
  const row = useRef<HTMLElement>(null);
  const { pathname } = useLocation();

  // The chosen chip may be past the edge, e.g. after a reload.
  useEffect(() => {
    row.current?.querySelector(".active")?.scrollIntoView({ inline: "nearest", block: "nearest" });
  }, [pathname, categories.length]);

  return (
    <nav ref={row} className="list-chips" aria-label="Siyahılar">
      <NavLink to="/completed" className={chip}>
        Tamamlananlar
      </NavLink>
      {categories.map((c) => (
        <NavLink key={c.id} to={`/category/${c.id}`} className={chip}>
          <span className="dot" style={{ background: c.color }} />
          {c.name}
        </NavLink>
      ))}
    </nav>
  );
}
