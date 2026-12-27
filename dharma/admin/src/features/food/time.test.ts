import { formatDay, formatInstant, instantAt } from "./time";

describe("times of an outlet", () => {
  it("reads a time on the clock of the outlet, whatever the time zone of the browser", () => {
    expect(instantAt("2027-01-15T09:30", "Asia/Kolkata")).toBe("2027-01-15T04:00:00.000Z");
    expect(instantAt("2027-01-01T01:00", "Asia/Kolkata")).toBe("2026-12-31T19:30:00.000Z");
    expect(instantAt("2027-07-15T09:30", "Europe/Berlin")).toBe("2027-07-15T07:30:00.000Z");
    expect(instantAt("2027-01-15T09:30", "Europe/Berlin")).toBe("2027-01-15T08:30:00.000Z");
  });

  it("uses the right side of a change of the clocks", () => {
    // Berlin goes from 02:00 to 03:00 on 28 March 2027 and back from 03:00 to 02:00 on 31 October.
    expect(instantAt("2027-03-28T01:59", "Europe/Berlin")).toBe("2027-03-28T00:59:00.000Z");
    expect(instantAt("2027-03-28T03:00", "Europe/Berlin")).toBe("2027-03-28T01:00:00.000Z");
    expect(instantAt("2027-03-28T02:30", "Europe/Berlin")).toBeNull();
    expect(instantAt("2027-10-31T02:30", "Europe/Berlin")).toBe("2027-10-31T00:30:00.000Z");
  });

  it.each(["", "2027-01-15", "2027-13-01T10:00", "tomorrow"])("refuses %j", (value) => {
    expect(instantAt(value, "Asia/Kolkata")).toBeNull();
  });

  it("shows an instant on the clock of the outlet and a date without moving it", () => {
    expect(formatInstant("2026-12-31T19:30:00Z", "Asia/Kolkata")).toContain("2027");
    expect(formatDay("2027-01-01")).toContain("2027");
  });
});
