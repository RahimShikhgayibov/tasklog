// While the server is waking up the app may already be on screen (the cached
// "Bu gün"). Requests made then wait here instead of failing one by one, and
// go out once the server has answered /auth/me. The gate is normally open.

let waiting: { promise: Promise<void>; open: () => void } | null = null;

export function closeGate() {
  if (waiting) return;
  let open = () => {};
  const promise = new Promise<void>((resolve) => (open = resolve));
  waiting = { promise, open };
}

/** The waiting requests go out, in the order they came. */
export function openGate() {
  waiting?.open();
  waiting = null;
}

/** The waiting requests are never sent (and never answered: whoever drops them also forgets the queries and mutations). */
export function dropWaiting() {
  waiting = null;
}

export const passGate = (): Promise<void> | undefined => waiting?.promise;
