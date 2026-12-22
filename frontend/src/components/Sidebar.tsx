import { useState, type FormEvent } from "react";
import { NavLink } from "react-router";
import { useAreas, useCategories, useCategoryMutations, useLogout, useTaskCounts } from "../api/hooks";
import { areaCount, areaTone, plainCategories } from "../lib/areas";
import { useOffWhileWaking } from "../lib/waking";
import { AddArea } from "./AddArea";
import { AreaIcon } from "./AreaIcon";
import { ColorDots, nextColor } from "./ColorDots";
import {
  CalendarIcon,
  ChartIcon,
  CheckCircleIcon,
  CheckIcon,
  HistoryIcon,
  InboxIcon,
  LogoutIcon,
  PlusIcon,
  SunIcon,
} from "./Icons";

const navClass = ({ isActive }: { isActive: boolean }) => (isActive ? "nav-link active" : "nav-link");

export function Sidebar() {
  const { data: counts } = useTaskCounts(new Date());
  const { data: categories = [] } = useCategories();
  const areas = useAreas();
  // Not before it is known which of them are areas: they would jump away.
  const plain = areas.isPending ? [] : plainCategories(categories, areas.data ?? []);
  const logout = useLogout();

  return (
    <nav className="sidebar" aria-label="Əsas menyu">
      <div className="brand">
        <span className="brand-mark">
          <CheckIcon size={18} />
        </span>
        <span className="brand-name">Tasklog</span>
      </div>

      <div className="nav-group">
        <NavLink to="/" end className={navClass}>
          <SunIcon />
          <span className="nav-label">Bu gün</span>
          {counts ? <span className="nav-count">{counts.today}</span> : null}
        </NavLink>
        <NavLink to="/upcoming" className={navClass}>
          <CalendarIcon />
          <span className="nav-label">Gələcək</span>
          {counts ? <span className="nav-count">{counts.upcoming}</span> : null}
        </NavLink>
        <NavLink to="/all" className={navClass}>
          <InboxIcon />
          <span className="nav-label">Bütün tapşırıqlar</span>
          {counts ? <span className="nav-count">{counts.allOpen}</span> : null}
        </NavLink>
        <NavLink to="/completed" className={navClass}>
          <CheckCircleIcon />
          <span className="nav-label">Tamamlananlar</span>
        </NavLink>
      </div>

      <div className="nav-group">
        <p className="nav-heading">SAHƏLƏR</p>
        {areas.data?.map((a) => {
          const { done, total } = areaCount(a, counts);
          return (
            <NavLink key={a.id} to={`/areas/${a.id}`} className={navClass} style={areaTone(a.color)}>
              <span className="nav-area-icon">
                <AreaIcon icon={a.icon} size={16} />
              </span>
              <span className="nav-label">{a.name}</span>
              {total > 0 ? (
                <span className="nav-count">
                  {done}/{total}
                </span>
              ) : null}
            </NavLink>
          );
        })}
        <AddArea className="nav-link nav-button nav-add-area" />
      </div>

      <div className="nav-group">
        <p className="nav-heading">KATEQORİYALAR</p>
        {plain.map((c) => (
          <NavLink key={c.id} to={`/category/${c.id}`} className={navClass}>
            <span className="swatch" style={{ background: c.color }} />
            <span className="nav-label">{c.name}</span>
            {counts ? <span className="nav-count">{counts.byCategory[c.id] ?? 0}</span> : null}
          </NavLink>
        ))}
        <AddCategory firstColor={nextColor(categories.length)} />
      </div>

      <div className="nav-group">
        <p className="nav-heading">JURNAL</p>
        <NavLink to="/log" className={navClass}>
          <HistoryIcon />
          <span className="nav-label">Tarixçə və jurnal</span>
        </NavLink>
        <NavLink to="/stats" className={navClass}>
          <ChartIcon />
          <span className="nav-label">Statistika</span>
        </NavLink>
      </div>

      <div className="nav-group nav-bottom">
        <button type="button" className="nav-link nav-button logout" onClick={() => logout.mutate()}>
          <LogoutIcon />
          <span className="nav-label">Çıxış</span>
        </button>
      </div>
    </nav>
  );
}

function AddCategory({ firstColor }: { firstColor: string }) {
  const [open, setOpen] = useState(false);
  const [name, setName] = useState("");
  const [color, setColor] = useState(firstColor);
  const { create } = useCategoryMutations();
  const off = useOffWhileWaking();

  if (!open) {
    return (
      <button
        type="button"
        className="nav-link nav-button"
        {...off}
        onClick={() => {
          setColor(firstColor);
          setOpen(true);
        }}
      >
        <PlusIcon />
        <span className="nav-label">Kateqoriya əlavə et</span>
      </button>
    );
  }

  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (!name.trim()) return;
    create.mutate(
      { name: name.trim(), color },
      {
        onSuccess: () => {
          setName("");
          setOpen(false);
        },
      },
    );
  };

  return (
    <form className="add-category" onSubmit={submit}>
      <label className="sr-only" htmlFor="new-category-name">
        Kateqoriya adı
      </label>
      <input
        id="new-category-name"
        className="input"
        autoFocus
        placeholder="Kateqoriya adı"
        value={name}
        onChange={(e) => setName(e.target.value)}
        onKeyDown={(e) => e.key === "Escape" && setOpen(false)}
      />
      <ColorDots value={color} onChange={setColor} />
      {create.error ? <p className="form-error">{create.error.message}</p> : null}
      <div className="row gap-8">
        <button type="submit" className="btn btn-dark btn-sm" disabled={create.isPending}>
          Əlavə et
        </button>
        <button type="button" className="btn btn-ghost btn-sm" onClick={() => setOpen(false)}>
          Ləğv et
        </button>
      </div>
    </form>
  );
}
