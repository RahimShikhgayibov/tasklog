import { describe, expect, it } from "vitest";
import { calendarNotice, calendarNoticeText, nextTarget, withoutParams } from "./calendarRedirect";

describe("nextTarget", () => {
  it("accepts the calendar connect address", () => {
    expect(nextTarget("?next=/api/calendar/connect")).toBe("/api/calendar/connect");
    expect(nextTarget("?next=%2Fapi%2Fcalendar%2Fconnect")).toBe("/api/calendar/connect");
  });

  it.each([
    "",
    "?next=",
    "?next=https://evil.example/",
    "?next=//evil.example/api/calendar/connect",
    "?next=/api/calendar/connect/../../logout",
    "?next=/api/calendar/connect?x=1",
    "?next=/api/calendar/callback",
    "?next=/API/calendar/connect",
    "?next=javascript:alert(1)",
    "?next=%20/api/calendar/connect",
  ])("refuses %s", (search) => {
    expect(nextTarget(search)).toBeNull();
  });
});

describe("calendarNotice", () => {
  it("reads connected and denied", () => {
    expect(calendarNotice("?calendar=connected")).toBe("connected");
    expect(calendarNotice("?x=1&calendar=denied")).toBe("denied");
  });

  it("ignores anything else", () => {
    expect(calendarNotice("")).toBeNull();
    expect(calendarNotice("?calendar=<b>hi</b>")).toBeNull();
    expect(calendarNotice("?calendar=")).toBeNull();
  });

  it("has a text for each", () => {
    expect(calendarNoticeText("connected")).toContain("Google Calendar qoşuldu");
    expect(calendarNoticeText("denied")).toContain("/calendar");
  });
});

describe("withoutParams", () => {
  it("removes only the named parameters", () => {
    expect(withoutParams("?calendar=connected", ["calendar"])).toBe("");
    expect(withoutParams("?a=1&calendar=denied&b=2", ["calendar"])).toBe("?a=1&b=2");
    expect(withoutParams("", ["calendar"])).toBe("");
  });
});
