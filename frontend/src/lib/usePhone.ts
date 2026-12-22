import { useSyncExternalStore } from "react";

// The same width as the "small screens" block in styles.css.
const query = window.matchMedia("(max-width: 720px)");

const subscribe = (onChange: () => void) => {
  query.addEventListener("change", onChange);
  return () => query.removeEventListener("change", onChange);
};

/** true on a phone-sized window: tab bar and bottom sheets instead of the sidebar and side panel. */
export const usePhone = () => useSyncExternalStore(subscribe, () => query.matches);
