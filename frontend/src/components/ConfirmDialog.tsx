import { useLayoutEffect, useRef } from "react";

interface Props {
  text: string;
  confirmLabel: string;
  pending: boolean;
  error?: string;
  onConfirm: () => void;
  onClose: () => void;
}

/** A question before something is taken away. A native modal <dialog>; rendered = open. */
export function ConfirmDialog({ text, confirmLabel, pending, error, onConfirm, onClose }: Props) {
  const ref = useRef<HTMLDialogElement>(null);

  useLayoutEffect(() => {
    const dialog = ref.current!;
    dialog.showModal();
    return () => dialog.close();
  }, []);

  return (
    <dialog
      ref={ref}
      className="confirm"
      role="alertdialog"
      aria-label={text}
      // Esc.
      onCancel={(e) => {
        e.preventDefault();
        onClose();
      }}
      onClose={() => {
        if (!ref.current?.open) onClose();
      }}
    >
      <p>{text}</p>
      {error ? (
        <p className="form-error" role="alert">
          {error}
        </p>
      ) : null}
      <div className="row gap-8 confirm-buttons">
        <button type="button" className="btn btn-ghost" onClick={onClose}>
          İmtina
        </button>
        <button type="button" className="btn btn-dark" disabled={pending} onClick={onConfirm}>
          {confirmLabel}
        </button>
      </div>
    </dialog>
  );
}
