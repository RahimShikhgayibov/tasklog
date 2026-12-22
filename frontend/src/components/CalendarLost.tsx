import { CALENDAR_CONNECT_PATH } from "../lib/calendarRedirect";
import { formatTime } from "../lib/dates";

/** Above the grid while Google Calendar cannot be read. `since`: when the meetings shown were read; null = none kept. */
export function CalendarLost({ since }: { since: string | null }) {
  return (
    <div className="calendar-lost" role="status">
      <span className="grow">
        Google Calendar ilə əlaqə yoxdur
        {since ? ` · Görüşlər ${formatTime(new Date(since))} vəziyyətinə görədir` : null}
      </span>
      {/* A server address (it goes on to Google), not a page of the app. */}
      <a className="btn btn-outline btn-sm" href={CALENDAR_CONNECT_PATH}>
        Yenidən qoş
      </a>
    </div>
  );
}
