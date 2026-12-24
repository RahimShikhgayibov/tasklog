import { useEffect, useState } from "react";
import { Navigate, Route, Routes, useLocation, useNavigate } from "react-router";
import { useAuth } from "./api/hooks";
import { Sidebar } from "./components/Sidebar";
import { TabBar } from "./components/TabBar";
import { calendarNotice, calendarNoticeText, nextTarget, withoutParams, type CalendarNotice } from "./lib/calendarRedirect";
import { usePhone } from "./lib/usePhone";
import { useWakingServer, WakingContext } from "./lib/waking";
import { AreaPage } from "./pages/AreaPage";
import { AreasPage } from "./pages/AreasPage";
import { FinishedPlansPage } from "./pages/FinishedPlansPage";
import { LoginPage, StartingScreen } from "./pages/LoginPage";
import { LogPage } from "./pages/LogPage";
import { StatsPage } from "./pages/StatsPage";
import { TasksPage } from "./pages/TasksPage";

export function App() {
  const auth = useAuth();
  const slow = useAfter(3000, auth.isPending);
  const phone = usePhone();
  const waking = useWakingServer(); // the cached "Bu gün" is on screen

  if (auth.data === undefined && !waking.since) {
    return <StartingScreen slow={slow} error={auth.isError} onRetry={() => auth.refetch()} />;
  }
  if (auth.data === false) return <LoginPage />;

  // Logged in on "/?next=/api/calendar/connect" (from Telegram's /calendar link): on to Google.
  const next = nextTarget(window.location.search);
  if (next && !waking.since && waking.waiting === 0) return <LeaveTo url={next} />;

  return (
    <WakingContext value={waking}>
      <div className="app">
        {waking.since ? <div className="wake-bar" role="progressbar" aria-label="Server oyanır" /> : null}
        {phone ? null : <Sidebar />}
        <main className="content">
          <CalendarNoticeBar />
          <Routes>
            <Route path="/" element={<TasksPage view="today" />} />
            <Route path="/upcoming" element={<TasksPage view="upcoming" />} />
            <Route path="/all" element={<TasksPage view="all" />} />
            <Route path="/completed" element={<TasksPage view="completed" />} />
            <Route path="/category/:id" element={<TasksPage view="category" />} />
            <Route path="/areas" element={<AreasPage />} />
            <Route path="/areas/:id/finished" element={<FinishedPlansPage />} />
            {/* One element for all of them: a plan opens beside the area, and the form over it. */}
            <Route path="/areas/:id" element={<AreaPage />}>
              <Route path="plans/new" element={null} />
              <Route path="plans/:planId" element={null} />
              <Route path="plans/:planId/edit" element={null} />
            </Route>
            <Route path="/log" element={<LogPage />} />
            <Route path="/stats" element={<StatsPage />} />
            <Route path="*" element={<Navigate to="/" replace />} />
          </Routes>
        </main>
        {phone ? <TabBar /> : null}
      </div>
    </WakingContext>
  );
}

/** Leaves the app for a server address (the page is replaced, so "back" does not return here). */
function LeaveTo({ url }: { url: string }) {
  useEffect(() => window.location.replace(url), [url]);
  return <StartingScreen slow={false} error={false} onRetry={() => {}} />;
}

/** "?calendar=connected|denied" after Google: a short notice; the parameter leaves the address at once. */
function CalendarNoticeBar() {
  const location = useLocation();
  const navigate = useNavigate();
  const [notice, setNotice] = useState<CalendarNotice | null>(() => calendarNotice(location.search));

  useEffect(() => {
    if (calendarNotice(location.search) === null) return;
    navigate({ pathname: location.pathname, search: withoutParams(location.search, ["calendar"]), hash: location.hash }, { replace: true });
  }, [location, navigate]);

  useEffect(() => {
    if (!notice) return;
    const id = setTimeout(() => setNotice(null), 8000);
    return () => clearTimeout(id);
  }, [notice]);

  if (!notice) return null;
  return (
    <div className={`calendar-notice ${notice}`} role="status">
      <span>{calendarNoticeText(notice)}</span>
      <button type="button" className="calendar-notice-close" aria-label="Bağla" onClick={() => setNotice(null)}>
        ×
      </button>
    </div>
  );
}

/** true once `active` has stayed true for `ms` milliseconds. */
function useAfter(ms: number, active: boolean): boolean {
  const [done, setDone] = useState(false);
  useEffect(() => {
    if (!active) {
      setDone(false);
      return;
    }
    const id = setTimeout(() => setDone(true), ms);
    return () => clearTimeout(id);
  }, [ms, active]);
  return done;
}
