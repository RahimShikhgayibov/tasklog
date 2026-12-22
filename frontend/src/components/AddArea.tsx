import { useId, useState, type FormEvent } from "react";
import { useNavigate } from "react-router";
import { useAreaMutations, useAreas, useCategories } from "../api/hooks";
import type { AreaIconName, Category } from "../api/types";
import { plainCategories } from "../lib/areas";
import { usePhone } from "../lib/usePhone";
import { useOffWhileWaking } from "../lib/waking";
import { AREA_ICONS } from "./AreaIcon";
import { BottomSheet } from "./BottomSheet";
import { ColorDots, nextColor } from "./ColorDots";
import { PlusIcon } from "./Icons";
import { Segmented } from "./Segmented";

/** "Sahə əlavə et": a button that becomes the form; on a phone the form is in a sheet. */
export function AddArea({ className }: { className: string }) {
  const [open, setOpen] = useState(false);
  const phone = usePhone();
  const off = useOffWhileWaking();
  // Without both lists the form could offer what is an area already.
  const { data: categories } = useCategories();
  const { data: areas } = useAreas();
  const ready = categories !== undefined && areas !== undefined;

  const form = ready && open ? <AreaForm categories={categories} plain={plainCategories(categories, areas)} onClose={() => setOpen(false)} /> : null;
  if (form && !phone) return form;
  return (
    <>
      <button type="button" className={className} title={off.title} disabled={off.disabled || !ready} onClick={() => setOpen(true)}>
        <PlusIcon size={16} />
        <span className="nav-label">Sahə əlavə et</span>
      </button>
      {form ? (
        <BottomSheet label="Sahə əlavə et" onClose={() => setOpen(false)}>
          {form}
        </BottomSheet>
      ) : null}
    </>
  );
}

function AreaForm({ categories, plain, onClose }: { categories: Category[]; plain: Category[]; onClose: () => void }) {
  const id = useId();
  const navigate = useNavigate();
  const { create } = useAreaMutations();
  const [chosen, setChosen] = useState<"existing" | "new">("existing");
  const [categoryId, setCategoryId] = useState(plain[0]?.id);
  const [name, setName] = useState("");
  const [color, setColor] = useState(nextColor(categories.length));
  const [icon, setIcon] = useState<AreaIconName>("heart");
  const source = plain.length === 0 ? "new" : chosen;

  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (source === "new" && !name.trim()) return;
    const input = source === "new" ? { name: name.trim(), color, icon } : { categoryId, icon };
    create.mutate(input, {
      onSuccess: (area) => {
        onClose();
        navigate(`/areas/${area.id}`);
      },
    });
  };

  return (
    <form className="add-category add-area" aria-label="Sahə əlavə et" onSubmit={submit} onKeyDown={(e) => e.key === "Escape" && onClose()}>
      {plain.length > 0 ? (
        <Segmented
          label="Kateqoriya"
          options={[
            { value: "existing", label: "Mövcud kateqoriya" },
            { value: "new", label: "Yeni" },
          ]}
          value={source}
          onChange={setChosen}
        />
      ) : null}
      {source === "existing" ? (
        <>
          <label className="sr-only" htmlFor={`${id}-category`}>
            Kateqoriya
          </label>
          <select id={`${id}-category`} className="input" value={categoryId} onChange={(e) => setCategoryId(e.target.value)}>
            {plain.map((c) => (
              <option key={c.id} value={c.id}>
                {c.name}
              </option>
            ))}
          </select>
        </>
      ) : (
        <>
          <label className="sr-only" htmlFor={`${id}-name`}>
            Sahə adı
          </label>
          <input
            id={`${id}-name`}
            className="input"
            autoFocus
            maxLength={50}
            placeholder="Sahə adı"
            value={name}
            onChange={(e) => setName(e.target.value)}
          />
          <ColorDots value={color} onChange={setColor} />
        </>
      )}
      <div className="icon-row" role="radiogroup" aria-label="İkon">
        {AREA_ICONS.map(({ name: value, label, Icon }) => (
          <button
            key={value}
            type="button"
            role="radio"
            aria-checked={value === icon}
            aria-label={label}
            title={label}
            className={value === icon ? "icon-choice selected" : "icon-choice"}
            onClick={() => setIcon(value)}
          >
            <Icon size={18} />
          </button>
        ))}
      </div>
      {create.error ? (
        <p className="form-error" role="alert">
          {create.error.message}
        </p>
      ) : null}
      <div className="row gap-8">
        <button type="submit" className="btn btn-dark btn-sm" disabled={create.isPending}>
          Əlavə et
        </button>
        <button type="button" className="btn btn-ghost btn-sm" onClick={onClose}>
          Ləğv et
        </button>
      </div>
    </form>
  );
}
