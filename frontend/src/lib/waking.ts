import { useQueryClient, type QueryClient } from "@tanstack/react-query";
import { createContext, useContext, useEffect, useState } from "react";
import { closeGate, dropWaiting, openGate } from "../api/gate";
import { hasTaskWrites, keys, useAuth } from "../api/hooks";
import { toDateKey } from "./dates";
import { clearMeetings } from "./meetings";
import { clearTodayCache, keepToday, readTodayCache, showCached } from "./todayCache";

// "Server oyanır": the free server can take a minute to start. After a moment
// without an answer the app opens with the last loaded "Bu gün". Looking and
// completing work; the ticks wait in the write queue (see api/gate.ts).

const SHOW_CACHED_AFTER_MS = 1500;
const ASK_AGAIN_AFTER_MS = 5000;

/** Shows today's kept data and holds every request back. Returns when the data was loaded; null = nothing for today. */
export function startWaking(qc: QueryClient, now: Date): string | null {
  const cache = readTodayCache(toDateKey(now));
  if (!cache) return null;
  closeGate();
  showCached(qc, cache);
  return cache.savedAt;
}

/** The server is up and knows the user: everything that waited goes out. */
export function serverAwake(qc: QueryClient) {
  // With ticks in the queue, a list loaded beside them would show them undone
  // for a moment. The last write loads the tasks again anyway.
  if (hasTaskWrites(qc)) void qc.cancelQueries({ queryKey: keys.tasks });
  openGate();
}

/** Logged out, or the server said 401: nothing of the user stays, and nothing waiting is sent. */
export function forgetUser(qc: QueryClient) {
  dropWaiting();
  qc.getMutationCache().clear();
  qc.removeQueries({ predicate: (q) => q.queryKey[0] !== keys.auth[0] });
  clearTodayCache();
  clearMeetings();
}

/** For the app's root. While waking: when the data on screen was loaded. Otherwise null. */
export function useWakingServer(): string | null {
  const qc = useQueryClient();
  const auth = useAuth();
  const { data: loggedIn, isError, refetch } = auth;
  const unknown = loggedIn === undefined;
  const [since, setSince] = useState<string | null>(null);

  useEffect(() => {
    if (!unknown) return;
    const id = setTimeout(() => setSince(startWaking(qc, new Date())), SHOW_CACHED_AFTER_MS);
    return () => clearTimeout(id);
  }, [unknown, qc]);

  useEffect(() => {
    if (loggedIn === undefined) return;
    if (!loggedIn) return forgetUser(qc);
    serverAwake(qc);
    return keepToday(qc);
  }, [loggedIn, qc]);

  // The cached page has no "Yenidən yoxla" button: ask again by itself.
  const waking = unknown ? since : null;
  useEffect(() => {
    if (!waking || !isError) return;
    const id = setTimeout(() => void refetch(), ASK_AGAIN_AFTER_MS);
    return () => clearTimeout(id);
  }, [waking, isError, refetch]);

  return waking;
}

/** What useWakingServer returned, for the pages. */
export const WakingContext = createContext<string | null>(null);

export const useWaking = () => useContext(WakingContext);

/** For the controls that need the server: switched off while it wakes up, and saying why. */
export function useOffWhileWaking(): { disabled: boolean; title: string | undefined } {
  const waking = useWaking() !== null;
  return { disabled: waking, title: waking ? "Server oyanır" : undefined };
}
