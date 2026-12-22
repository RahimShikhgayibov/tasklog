import type { ComponentType } from "react";
import type { AreaIconName } from "../api/types";
import { BoltIcon, BookIcon, HeartIcon, PulseIcon, TargetIcon } from "./Icons";

export const AREA_ICONS: { name: AreaIconName; label: string; Icon: ComponentType<{ size?: number }> }[] = [
  { name: "heart", label: "Ürək", Icon: HeartIcon },
  { name: "pulse", label: "Nəbz", Icon: PulseIcon },
  { name: "book", label: "Kitab", Icon: BookIcon },
  { name: "target", label: "Hədəf", Icon: TargetIcon },
  { name: "bolt", label: "İldırım", Icon: BoltIcon },
];

export function AreaIcon({ icon, size }: { icon: string; size: number }) {
  const Icon = AREA_ICONS.find((i) => i.name === icon)?.Icon ?? TargetIcon;
  return <Icon size={size} />;
}
