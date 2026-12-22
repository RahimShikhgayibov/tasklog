import type { TaskKind } from "../api/types";
import { BoltIcon, TargetIcon } from "./Icons";

/** Dərin fokus = target, Vacib iş = bolt, in the kind's own colour; Adi has none. Decorative: the caller names the kind. */
export function KindIcon({ kind, size = 14 }: { kind: TaskKind; size?: number }) {
  if (kind === "Normal") return null;
  return kind === "Deep" ? (
    <TargetIcon size={size} className="kind-deep" />
  ) : (
    <BoltIcon size={size} className="kind-quick" />
  );
}
