/** The lengths offered in the detail panel, in minutes. */
export const ESTIMATE_CHIPS = [15, 30, 45, 60, 90, 120];

/** The chips to show: a length of the task's own (20, say) comes last. The active one is `minutes`. */
export const estimateChips = (minutes: number): number[] =>
  ESTIMATE_CHIPS.includes(minutes) ? ESTIMATE_CHIPS : [...ESTIMATE_CHIPS, minutes];
