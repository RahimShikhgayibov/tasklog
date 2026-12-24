import { useState } from "react";
import { usePlanMutations } from "../api/hooks";
import type { Plan } from "../api/types";
import { useOffWhileWaking } from "../lib/waking";
import { ConfirmDialog } from "./ConfirmDialog";
import { PopoverMenu, type MenuItem } from "./PopoverMenu";

const QUESTIONS = {
  finish: { text: "Plan bitəcək. Bugünkü edilməmiş işi silinəcək.", confirmLabel: "Bitir" },
  remove: { text: "Plan və onun tarixçəsi silinəcək. Edilmiş işlər qalır.", confirmLabel: "Sil" },
};

/** What can be done with a plan, for its menu and for the buttons of its detail. `dialog` and `error` are to be rendered. */
export function usePlanActions(plan: Plan, onRemoved?: () => void) {
  const [asking, setAsking] = useState<keyof typeof QUESTIONS | null>(null);
  const { act, remove } = usePlanMutations();
  const paused = plan.status === "Paused";
  const mutation = asking === "remove" ? remove : act;
  const close = () => {
    act.reset();
    remove.reset();
    setAsking(null);
  };

  return {
    pause: { label: paused ? "Davam et" : "Fasilə ver", pending: act.isPending, run: () => act.mutate({ id: plan.id, action: paused ? "resume" : "pause" }) },
    askFinish: () => {
      act.reset();
      setAsking("finish");
    },
    askRemove: () => setAsking("remove"),
    error: asking ? undefined : act.error?.message,
    dialog: asking ? (
      <ConfirmDialog
        {...QUESTIONS[asking]}
        pending={mutation.isPending}
        error={mutation.error?.message}
        onConfirm={() => {
          if (asking === "finish") act.mutate({ id: plan.id, action: "finish" }, { onSuccess: close });
          else
            remove.mutate(plan, {
              onSuccess: () => {
                close();
                onRemoved?.();
              },
            });
        }}
        onClose={close}
      />
    ) : null,
  };
}

export const planPath = (plan: Pick<Plan, "id" | "areaId">) => `/areas/${plan.areaId}/plans/${plan.id}`;

/** For a plan that has not ended. */
export function PlanMenu({ plan, actions }: { plan: Plan; actions: ReturnType<typeof usePlanActions> }) {
  const off = useOffWhileWaking();
  const button = (label: string, onClick: () => void): MenuItem => ({ label, onClick, ...off });
  const items = [
    button(actions.pause.label, actions.pause.run),
    { label: "Redaktə", to: `${planPath(plan)}/edit` },
    button("Planı bitir", actions.askFinish),
    button("Sil", actions.askRemove),
  ];
  return <PopoverMenu label="Plan menyusu" className="plan-menu-btn" iconSize={18} items={items} />;
}
