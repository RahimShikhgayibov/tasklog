/**
 * Google Calendar is connected from Telegram (/calendar): the link opens
 * /api/calendar/connect, which sends a visitor who is not logged in to
 * "/?next=/api/calendar/connect". After the login the app goes on there.
 * Only that one address is accepted as `next`: anything else would make the
 * login page a way to send people to any site (an "open redirect").
 *
 * Coming back, Google's answer arrives as ?calendar=connected|denied: a short
 * notice, and the parameter is taken out of the address.
 */

export const CALENDAR_CONNECT_PATH = "/api/calendar/connect";

/** Where to go after the login: the connect address, or nothing. */
export function nextTarget(search: string): string | null {
  return new URLSearchParams(search).get("next") === CALENDAR_CONNECT_PATH ? CALENDAR_CONNECT_PATH : null;
}

export type CalendarNotice = "connected" | "denied";

export function calendarNotice(search: string): CalendarNotice | null {
  const value = new URLSearchParams(search).get("calendar");
  return value === "connected" || value === "denied" ? value : null;
}

export function calendarNoticeText(notice: CalendarNotice): string {
  return notice === "connected"
    ? "✅ Google Calendar qoşuldu. Planın blokları təqvimdə görünəcək."
    : "Google Calendar-a icazə verilmədi. Yenidən cəhd üçün Telegram-da /calendar yaz.";
}

/** The query string without the given parameters ("" when nothing is left). */
export function withoutParams(search: string, names: readonly string[]): string {
  const params = new URLSearchParams(search);
  for (const name of names) params.delete(name);
  const rest = params.toString();
  return rest ? `?${rest}` : "";
}
