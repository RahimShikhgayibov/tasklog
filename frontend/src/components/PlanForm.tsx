import { useEffect, useId, useLayoutEffect, useRef, useState, type FormEvent, type ReactNode } from "react";
import { addDays } from "date-fns";
import { useAreas, usePlan, usePlanMutations } from "../api/hooks";
import type { Area, Plan } from "../api/types";
import { areaTone } from "../lib/areas";
import { toDateKey } from "../lib/dates";
import {
  courseUnit,
  draftErrors,
  draftOf,
  DURATIONS,
  formatDay,
  INTERVAL,
  intervalText,
  LENGTH,
  MAX_START_IN_DAYS,
  newDraft,
  previewText,
  toPlanInput,
  WEEKDAYS,
  type PlanDraft,
} from "../lib/plans";
import { useOffWhileWaking } from "../lib/waking";
import { AreaIcon } from "./AreaIcon";
import { CloseIcon } from "./Icons";
import { Segmented } from "./Segmented";

const FORM_ID = "plan-form";

interface Props {
  /** The area whose page it was opened from. */
  area: Area;
  /** Set: that plan is edited. Otherwise a new one. */
  planId?: string;
  onClose: () => void;
  onSaved: (plan: Plan) => void;
}

/** "Yeni plan" and "Planı redaktə et". A native modal <dialog>: a window on a desktop, the whole screen on a phone (styles.css). */
export function PlanForm({ area, planId, onClose, onSaved }: Props) {
  const ref = useRef<HTMLDialogElement>(null);
  const title = planId ? "Planı redaktə et" : "Yeni plan";
  const off = useOffWhileWaking();
  const { create, update } = usePlanMutations();
  const { data: plan, error } = usePlan(planId);
  const pending = create.isPending || update.isPending;
  const finished = plan?.status === "Finished";

  useLayoutEffect(() => {
    const dialog = ref.current!;
    dialog.showModal(); // it gives the focus to the first button
    dialog.querySelector<HTMLElement>("[data-focus]")?.focus();
    document.documentElement.classList.add("sheet-open"); // the page behind does not scroll
    return () => {
      document.documentElement.classList.remove("sheet-open");
      dialog.close();
    };
  }, []);

  // A finished plan does not change.
  useEffect(() => {
    if (finished) onClose();
  }, [finished, onClose]);

  const save = (draft: PlanDraft) => {
    const input = toPlanInput(draft);
    if (planId) update.mutate({ id: planId, input }, { onSuccess: onSaved });
    else create.mutate(input, { onSuccess: onSaved });
  };

  return (
    <dialog
      ref={ref}
      className="plan-form"
      aria-label={title}
      // Esc.
      onCancel={(e) => {
        e.preventDefault();
        onClose();
      }}
      onClose={() => {
        if (!ref.current?.open) onClose();
      }}
    >
      <header className="plan-form-head">
        <button type="button" className="text-btn plan-form-cancel" onClick={onClose}>
          Ləğv et
        </button>
        <h2>{title}</h2>
        <button type="button" className="icon-btn plan-form-close" aria-label="Bağla" onClick={onClose}>
          <CloseIcon />
        </button>
      </header>
      <div className="plan-form-body">
        {planId && !plan ? (
          <p className="muted" role="status">
            {error ? error.message : "Yüklənir…"}
          </p>
        ) : (
          <Fields area={area} plan={plan} disabled={off.disabled} error={(create.error ?? update.error)?.message} onSave={save} />
        )}
      </div>
      <footer className="plan-form-foot">
        <button type="button" className="btn btn-ghost" onClick={onClose}>
          Ləğv et
        </button>
        <button type="submit" form={FORM_ID} className="btn btn-primary" title={off.title} disabled={off.disabled || pending || (!!planId && !plan)}>
          {planId ? "Yadda saxla" : "Planı yarat"}
        </button>
      </footer>
    </dialog>
  );
}

interface FieldsProps {
  area: Area;
  plan: Plan | undefined;
  disabled: boolean;
  /** The server's answer. */
  error: string | undefined;
  onSave: (draft: PlanDraft) => void;
}

function Fields({ area, plan, disabled, error, onSave }: FieldsProps) {
  const id = useId();
  const { data: areas = [area] } = useAreas();
  const now = new Date();
  const [draft, setDraft] = useState(() => (plan ? draftOf(plan) : newDraft(area.id, now)));
  const [tried, setTried] = useState(false);
  const [choosingStart, setChoosingStart] = useState(false);
  const set = (change: Partial<PlanDraft>) => setDraft((d) => ({ ...d, ...change }));

  const course = draft.kind === "Course";
  const today = toDateKey(now);
  const started = plan !== undefined && plan.startDate <= today;
  const errors = draftErrors(draft, { now, plan });
  const shown = tried ? errors : {};
  const preview = previewText(draft, now, plan);

  const submit = (e: FormEvent) => {
    e.preventDefault();
    setTried(true);
    if (Object.keys(errors).length === 0) onSave(draft);
    else if (errors.title) document.getElementById(`${id}-title`)?.focus();
  };

  return (
    <form id={FORM_ID} noValidate onSubmit={submit}>
      <fieldset className="plan-fields" disabled={disabled}>
        <Field label="Sahə">
          <div className="chips" role="radiogroup" aria-label="Sahə">
            {areas.map((a) => (
              <button
                key={a.id}
                type="button"
                role="radio"
                aria-checked={a.id === draft.areaId}
                className={a.id === draft.areaId ? "chip area-chip active" : "chip area-chip"}
                style={areaTone(a.color)}
                disabled={!!plan}
                onClick={() => set({ areaId: a.id })}
              >
                <AreaIcon icon={a.icon} size={15} /> {a.name}
              </button>
            ))}
          </div>
        </Field>

        <Field label="Ad" htmlFor={`${id}-title`} error={shown.title}>
          <input
            id={`${id}-title`}
            className="input"
            data-focus={plan ? undefined : ""}
            maxLength={100}
            placeholder="Məs. Dərman kursu"
            value={draft.title}
            onChange={(e) => set({ title: e.target.value })}
          />
        </Field>

        <Field label="Növ" hint="Kurs: müəyyən gün sayı, sonra bitir. Rutin: bitmir.">
          <fieldset className="plan-fields" disabled={!!plan}>
            <Segmented
              label="Növ"
              options={[
                { value: "Course", label: "Kurs" },
                { value: "Routine", label: "Rutin" },
              ]}
              value={draft.kind}
              onChange={(kind) => set({ kind })}
            />
          </fieldset>
        </Field>

        <Field label="Nə vaxt" error={shown.weekdays}>
          <Segmented
            label="Nə vaxt"
            options={[
              { value: "Daily", label: "Hər gün" },
              { value: "Weekdays", label: "Həftə günləri" },
              { value: "EveryNDays", label: "N gündən bir" },
            ]}
            value={draft.schedule}
            onChange={(schedule) => set({ schedule })}
          />
          {draft.schedule === "Weekdays" ? (
            <div className="weekday-chips" role="group" aria-label="Həftə günləri">
              {WEEKDAYS.map((name, i) => {
                const on = (draft.weekdays & (1 << i)) !== 0;
                return (
                  <button
                    key={name}
                    type="button"
                    className={on ? "chip active" : "chip"}
                    aria-pressed={on}
                    onClick={() => setDraft((d) => ({ ...d, weekdays: d.weekdays ^ (1 << i) }))}
                  >
                    {name}
                  </button>
                );
              })}
            </div>
          ) : null}
          {draft.schedule === "EveryNDays" ? (
            <Stepper
              label="Neçə gündən bir"
              {...INTERVAL}
              value={draft.intervalDays}
              text={intervalText(draft.intervalDays).replace(/^\d+ /, "")}
              onChange={(intervalDays) => set({ intervalDays })}
            />
          ) : null}
        </Field>

        <Field label="Saat" hint="Sabit saatlı işi avtoplan tərpətmir." error={shown.fixedTime}>
          <Segmented
            label="Saat"
            options={[
              { value: "Fixed", label: "Sabit saat" },
              { value: "Anytime", label: "Gün ərzində" },
            ]}
            value={draft.timeMode}
            onChange={(timeMode) => set({ timeMode })}
          />
          {draft.timeMode === "Fixed" ? (
            <input type="time" className="input plan-time" aria-label="Saat" value={draft.fixedTime} onChange={(e) => set({ fixedTime: e.target.value })} />
          ) : null}
        </Field>

        <Field label="Müddət, dəq">
          <div className="chips estimate-chips" role="group" aria-label="Müddət, dəqiqə">
            {/* A length set elsewhere (20, say) comes last. */}
            {[...new Set([...DURATIONS, draft.durationMinutes])].map((n) => (
              <button
                key={n}
                type="button"
                className={n === draft.durationMinutes ? "chip active" : "chip"}
                aria-pressed={n === draft.durationMinutes}
                onClick={() => set({ durationMinutes: n })}
              >
                {n}
              </button>
            ))}
          </div>
        </Field>

        {course || !started ? (
          <Field label={course ? `Neçə ${courseUnit(draft.schedule)}` : "Başlanğıc"} error={shown.length ?? shown.startDate}>
            {course ? (
              <Stepper label="Kursun uzunluğu" {...LENGTH} value={draft.length} text={courseUnit(draft.schedule)} onChange={(length) => set({ length })} />
            ) : null}
            {started ? null : choosingStart ? (
              <label className="plan-start">
                başlayır:
                <input
                  type="date"
                  className="input plan-time"
                  autoFocus
                  min={today}
                  max={toDateKey(addDays(now, MAX_START_IN_DAYS))}
                  value={draft.startDate}
                  onChange={(e) => set({ startDate: e.target.value })}
                />
              </label>
            ) : (
              <button type="button" className="plan-start link" onClick={() => setChoosingStart(true)}>
                başlayır: {draft.startDate === today ? "bu gün" : formatDay(draft.startDate)}
              </button>
            )}
          </Field>
        ) : null}

        <Field
          label="Buraxılanda"
          hint={
            draft.onMiss === "Skip"
              ? "Dərman kimi işlərdə buraxılan gün sadəcə \"buraxıldı\" sayılır."
              : "Edilməyən iş növbəti plan gününə keçir, kurs uzanır."
          }
        >
          <Segmented
            label="Buraxılanda"
            options={[
              { value: "Skip", label: "Keç" },
              { value: "MoveToNext", label: "Sabaha keçir" },
            ]}
            value={draft.onMiss}
            onChange={(onMiss) => set({ onMiss })}
          />
        </Field>

        {preview ? (
          <div className="plan-preview" aria-live="polite">
            <strong>{preview.title}</strong>
            <span>{preview.text}</span>
          </div>
        ) : null}
      </fieldset>
      {error ? (
        <p className="form-error" role="alert">
          {error}
        </p>
      ) : null}
    </form>
  );
}

function Field({ label, htmlFor, hint, error, children }: { label: string; htmlFor?: string; hint?: string; error?: string; children: ReactNode }) {
  return (
    <div className="stack-6">
      {htmlFor ? (
        <label className="section-label" htmlFor={htmlFor}>
          {label}
        </label>
      ) : (
        <span className="section-label">{label}</span>
      )}
      {children}
      {hint ? <p className="plan-hint">{hint}</p> : null}
      {error ? (
        <p className="form-error" role="alert">
          {error}
        </p>
      ) : null}
    </div>
  );
}

interface StepperProps {
  label: string;
  min: number;
  max: number;
  value: number;
  /** After the number: "gün". */
  text: string;
  onChange: (value: number) => void;
}

/** "− 30 +"; the number can be typed too. */
function Stepper({ label, min, max, value, text, onChange }: StepperProps) {
  const [typed, setTyped] = useState<string | null>(null);
  const step = (by: number) => {
    setTyped(null);
    onChange(Math.min(max, Math.max(min, value + by)));
  };
  return (
    <div className="stepper">
      <button type="button" aria-label="Azalt" disabled={value <= min} onClick={() => step(-1)}>
        −
      </button>
      <input
        aria-label={label}
        inputMode="numeric"
        value={typed ?? value}
        onChange={(e) => {
          setTyped(e.target.value);
          const n = Number(e.target.value);
          if (Number.isInteger(n) && n >= min && n <= max) onChange(n);
        }}
        onBlur={() => setTyped(null)}
      />
      <button type="button" aria-label="Artır" disabled={value >= max} onClick={() => step(1)}>
        +
      </button>
      <span>{text}</span>
    </div>
  );
}
