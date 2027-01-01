import { AxiosError, type AxiosResponse } from "axios";

import {
  addDays,
  clockOf,
  describeDuration,
  describeSpans,
  describeSummary,
  planOf,
  problemsOfEntry,
  problemsOfWeek,
  readPostalCodes,
  reservedTimesOf,
  stateBefore,
  timeOf,
  todayIn,
  travelBuffers,
  usageOf,
  weekdayOf,
} from "./rules";
import { change, entry, schedule } from "./testData";
import type { CalendarEntryInput } from "./types";

const monday = "2027-03-08";
const onMonday = (over: Partial<CalendarEntryInput>) =>
  entry({ firstDate: monday, lastDate: monday, ...over });

describe("dates and times", () => {
  it("counts days without any time zone", () => {
    expect(weekdayOf(monday)).toBe("monday");
    expect(weekdayOf("2027-03-07")).toBe("sunday");
    expect(addDays("2027-02-28", 1)).toBe("2027-03-01");
  });

  it("takes today from the clock of the schedule", () => {
    const now = new Date("2027-03-01T20:00:00Z");
    expect(todayIn("Asia/Kolkata", now)).toBe("2027-03-02");
    expect(todayIn("America/New_York", now)).toBe("2027-03-01");
    expect(todayIn("Nowhere/Unknown", now)).toBe("2027-03-01");
  });

  it("names durations and the end of a day", () => {
    expect(travelBuffers.at(-1)).toBe(240);
    expect([0, 15, 60, 75, 120].map(describeDuration)).toEqual([
      "None",
      "15 minutes",
      "1 hour",
      "1 hour 15 minutes",
      "2 hours",
    ]);
    expect(timeOf(1440)).toBe("24:00");
    expect(clockOf("2027-03-08T09:30:00+05:30")).toBe("09:30");
  });
});

describe("what applies on one day", () => {
  const working = (...entries: CalendarEntryInput[]) =>
    describeSpans(planOf({ periods: schedule().periods, entries }, monday).working);

  it.each<[string, CalendarEntryInput[], string]>([
    ["the weekly hours", [], "09:00–12:00, 15:00–18:00"],
    ["nothing on a day off", [onMonday({})], "Not working"],
    [
      "nothing on a holiday within a range",
      [entry({ kind: "holiday", firstDate: "2027-03-01", lastDate: "2027-03-31" })],
      "Not working",
    ],
    [
      "less with an unavailable time",
      [onMonday({ kind: "unavailable", from: "10:00", until: "16:00" })],
      "09:00–10:00, 16:00–18:00",
    ],
    [
      "more with special hours, joined where they touch",
      [onMonday({ kind: "special_hours", from: "12:00", until: "15:00" })],
      "09:00–18:00",
    ],
    [
      "time off before special hours, in any order",
      [
        onMonday({ kind: "unavailable", from: "19:00", until: "21:00" }),
        onMonday({ kind: "special_hours", from: "18:00", until: "24:00" }),
      ],
      "09:00–12:00, 15:00–19:00, 21:00–24:00",
    ],
    [
      "no special hours on a day off",
      [onMonday({}), onMonday({ kind: "special_hours", from: "20:00", until: "22:00" })],
      "Not working",
    ],
    [
      "no change by another day",
      [entry({ firstDate: "2027-03-09", lastDate: "2027-03-09" })],
      "09:00–12:00, 15:00–18:00",
    ],
  ])("is %s", (_, entries, expected) => expect(working(...entries)).toBe(expected));
});

describe("input", () => {
  const period = (key: string, from: string, until: string, day = "monday" as const) => ({
    key,
    day,
    from,
    until,
  });

  it("accepts periods that touch, and marks the wrong ones", () => {
    expect(
      problemsOfWeek([period("a", "09:00", "12:00"), period("b", "12:00", "24:00")]).size,
    ).toBe(0);
    const problems = problemsOfWeek([
      period("late", "11:00", "13:00"),
      period("first", "08:00", "14:00"),
      period("open", "", "10:00"),
      period("turned", "18:00", "18:00"),
    ]);
    expect([...problems.keys()].sort()).toEqual(["late", "open", "turned"]);
    expect(problems.get("late")).toMatch(/overlaps/);
  });

  it("checks the days and times of an exception against the limits of the server", () => {
    const today = "2027-03-01";
    const check = (over: Partial<CalendarEntryInput>) =>
      Object.keys(problemsOfEntry(onMonday(over), today));
    expect(check({})).toEqual([]);
    expect(check({ firstDate: "", lastDate: "" })).toEqual(["firstDate", "lastDate"]);
    expect(check({ firstDate: "2027-02-28" })).toEqual(["firstDate"]);
    expect(check({ lastDate: "2027-03-07" })).toEqual(["lastDate"]);
    expect(check({ lastDate: addDays(today, 400) })).toEqual([]);
    expect(check({ lastDate: addDays(today, 401) })).toEqual(["lastDate"]);
    expect(check({ kind: "unavailable", from: "10:00", until: "10:00" })).toEqual(["until"]);
    expect(check({ kind: "special_hours", from: "", until: "" })).toEqual(["from", "until"]);
  });

  it("shows the use of the decided limits", () => {
    expect(usageOf(schedule())).toBe(
      "1 of 60 days off and holidays, 0 of 200 unavailable times, 0 of 200 special hours",
    );
  });

  it("reads many PIN codes, and refuses wrong, repeated and too many ones by name", () => {
    expect(readPostalCodes(" 411003, 411004;\n411005 ", ["411001"])).toEqual({
      codes: ["411003", "411004", "411005"],
      problem: null,
    });
    expect(readPostalCodes("", []).problem).toMatch(/at least one/);
    expect(readPostalCodes("411003 041100 4110", []).problem).toMatch(
      /Not a PIN code: 041100, 4110\./,
    );
    expect(readPostalCodes("411001 411003", ["411001"]).problem).toMatch(/entered twice: 411001\./);
    expect(readPostalCodes("411003 411003", []).problem).toMatch(/entered twice: 411003\./);
    const many = Array.from({ length: 200 }, (_, index) => String(400000 + index));
    expect(readPostalCodes(many.join(" "), []).codes).toHaveLength(200);
    expect(readPostalCodes("411001", many).problem).toMatch(/There would be 201/);
  });
});

describe("answers of the server", () => {
  const refusal = (code: string, detail: string) =>
    new AxiosError("refused", "ERR", undefined, {}, {
      status: 409,
      headers: {},
      data: { code, detail },
    } as AxiosResponse);

  it("takes only the times of ceremonies out of a refusal", () => {
    const detail =
      "Nothing was changed, because these ceremonies would lie outside the working time: 2027-03-08 09:00–10:30, 2027-03-08 23:00–2027-03-09 01:00 and 3 more.";
    expect(reservedTimesOf(refusal("schedule_time_reserved", detail))).toEqual([
      "2027-03-08 09:00–10:30",
      "2027-03-08 23:00–2027-03-09 01:00",
    ]);
    expect(reservedTimesOf(refusal("pandit_busy", detail))).toEqual([]);
    expect(reservedTimesOf(null)).toEqual([]);
  });

  it("puts the history into words, and never hides what it does not understand", () => {
    expect(describeSummary("hours_changed", "mon 09:00-12:00 15:00-18:00; sun 20:00-24:00")).toBe(
      "Monday: 09:00–12:00, 15:00–18:00\nSunday: 20:00–24:00",
    );
    expect(describeSummary("hours_changed", "none")).toBe("No working hours");
    expect(describeSummary("entry_added", "unavailable 2027-03-08 09:00-12:00")).toMatch(
      /^Unavailable for part of a day: .*2027.*, 09:00–12:00$/,
    );
    expect(describeSummary("entry_cancelled", "day_off 2027-03-08 to 2027-03-10")).toMatch(
      /^Day off: .* to .*$/,
    );
    for (const text of ["something new", "2 in total; added 411001"])
      for (const action of ["entry_added", "hours_changed", "service_area_changed"] as const)
        expect(describeSummary(action, text)).toBe(text);
  });

  it("finds the state before a change in the history itself", () => {
    const changes = [
      change({ scheduleVersion: 4, summary: "none" }),
      change({ scheduleVersion: 3, action: "settings_changed", summary: "Asia/Kolkata, 30 min" }),
      change({ scheduleVersion: 2 }),
    ];
    expect(stateBefore(changes, 0)).toBe("Monday: 09:00–12:00");
    expect(stateBefore(changes, 1)).toMatch(/at the beginning/);
    expect(stateBefore(changes, 2)).toBe("No working hours");
    expect(stateBefore([change({ action: "entry_added" })], 0)).toBeNull();
  });
});
