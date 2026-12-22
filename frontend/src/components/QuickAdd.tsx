import { useMemo, useState, type FormEvent, type RefObject } from "react";
import { useCategories, useTaskMutations } from "../api/hooks";
import type { CreateTaskInput } from "../api/types";
import { formatDue } from "../lib/dates";
import { kindLabel, priorityLabel, recurrenceLabel } from "../lib/labels";
import { parseQuickAdd } from "../lib/quickAdd";
import { useOffWhileWaking } from "../lib/waking";
import { PlusIcon } from "./Icons";
import { KindIcon } from "./KindIcon";

interface Props {
  /** Defaults applied when the line itself doesn't say (e.g. the current category page). */
  defaults?: Partial<CreateTaskInput>;
  onCreated?: (id: string) => void;
  /** In the phone's sheet: Esc closes the sheet, not just the syntax help. */
  inSheet?: boolean;
  inputRef?: RefObject<HTMLInputElement | null>;
}

export function QuickAdd({ defaults, onCreated, inSheet = false, inputRef }: Props) {
  const [text, setText] = useState("");
  const [help, setHelp] = useState(false);
  const { data: categories = [] } = useCategories();
  const { create } = useTaskMutations();
  const off = useOffWhileWaking();

  const parsed = useMemo(() => parseQuickAdd(text, categories), [text, categories]);
  const category = categories.find((c) => c.id === (parsed.categoryId ?? defaults?.categoryId));

  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (!parsed.title) return;
    create.mutate(
      {
        ...defaults,
        title: parsed.title,
        tags: parsed.tags,
        priority: parsed.priority ?? defaults?.priority,
        categoryId: parsed.categoryId ?? defaults?.categoryId ?? null,
        dueAt: parsed.dueAt?.toISOString() ?? defaults?.dueAt ?? null,
        recurrence: parsed.recurrence ?? defaults?.recurrence,
        kind: parsed.kind ?? defaults?.kind,
        estimateMinutes: parsed.estimateMinutes ?? defaults?.estimateMinutes,
      },
      {
        onSuccess: (task) => {
          setText("");
          onCreated?.(task.id);
        },
      },
    );
  };

  const hasHints =
    parsed.priority ||
    parsed.dueAt ||
    category ||
    parsed.tags.length > 0 ||
    parsed.recurrence ||
    parsed.kind ||
    parsed.estimateMinutes;

  return (
    <form className="card quick-add" onSubmit={submit}>
      <div className="quick-add-line">
        <PlusIcon className="accent" />
        <label className="sr-only" htmlFor="quick-add">
          Sürətli tapşırıq əlavə et
        </label>
        <input
          id="quick-add"
          ref={inputRef}
          className="bare-input grow"
          placeholder="Tapşırıq yaz… məs: Hesabat hazırla sabah 15:00 ~90dəq #iş !yüksək"
          aria-describedby={help ? "quick-add-help" : undefined}
          onFocus={() => setHelp(true)}
          onClick={() => setHelp(true)}
          onBlur={() => setHelp(false)}
          onKeyDown={(e) => {
            if (e.key === "Escape" && !inSheet) setHelp(false);
          }}
          value={text}
          onChange={(e) => setText(e.target.value)}
          autoComplete="off"
          {...off}
        />
        <button type="submit" className="btn btn-dark btn-sm" title={off.title} disabled={off.disabled || !parsed.title || create.isPending}>
          Əlavə et
        </button>
      </div>

      {hasHints ? (
        <div className="quick-add-hints" aria-live="polite">
          {parsed.priority ? <span className="chip-static">{priorityLabel(parsed.priority)}</span> : null}
          {parsed.dueAt ? <span className="chip-static">{formatDue(parsed.dueAt.toISOString())}</span> : null}
          {category ? (
            <span className="chip-static">
              <span className="dot" style={{ background: category.color }} />
              {category.name}
            </span>
          ) : null}
          {parsed.recurrence ? <span className="chip-static">{recurrenceLabel(parsed.recurrence)}</span> : null}
          {parsed.kind ? (
            <span className="chip-static">
              <KindIcon kind={parsed.kind} size={12} />
              {kindLabel(parsed.kind)}
            </span>
          ) : null}
          {parsed.estimateMinutes ? <span className="chip-static">~{parsed.estimateMinutes} dəq</span> : null}
          {parsed.tags.map((t) => (
            <span key={t} className="chip-static tag-text">
              #{t}
            </span>
          ))}
        </div>
      ) : null}

      {help ? (
        <p className="quick-add-help" id="quick-add-help">
          <code>#teq</code> <code>!yüksək</code> <code>@Kateqoriya</code> <code>sabah 15:00</code>{" "}
          <code>20.11</code> <code>hər gün</code> <code>~dərin</code> <code>~45dəq</code>
        </p>
      ) : null}

      {create.error ? <p className="form-error">{create.error.message}</p> : null}
    </form>
  );
}
