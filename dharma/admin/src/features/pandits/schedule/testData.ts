import { panditId } from "../testData";
import type { CalendarEntry, PanditSchedule, ScheduleChange } from "./types";

/** Invented data. No real person or place of work. */
export const pooja = { poojaId: "12121212-1212-4212-8212-121212121212", name: "Test Pooja" };
export const otherPooja = { poojaId: "34343434-3434-4434-8434-343434343434", name: "Draft Pooja" };

export const entry = (over: Partial<CalendarEntry> = {}): CalendarEntry => ({
  id: "entry-1",
  kind: "day_off",
  firstDate: "2027-03-01",
  lastDate: "2027-03-02",
  from: null,
  until: null,
  ...over,
});

export const schedule = (over: Partial<PanditSchedule> = {}): PanditSchedule => ({
  panditId,
  timeZone: "Asia/Kolkata",
  travelBufferMinutes: 75,
  periods: [
    { day: "monday", from: "09:00", until: "12:00" },
    { day: "monday", from: "15:00", until: "18:00" },
    { day: "saturday", from: "20:00", until: "24:00" },
  ],
  entries: [entry()],
  serviceArea: ["411001", "411002"],
  poojas: [
    { ...otherPooja, isPublished: false },
    { ...pooja, isPublished: true },
  ],
  lastChange: { by: "pandit", atUtc: "2026-12-31T08:00:00Z" },
  version: "s1-5",
  ...over,
});

export const change = (over: Partial<ScheduleChange> = {}): ScheduleChange => ({
  scheduleVersion: 2,
  action: "hours_changed",
  by: "pandit",
  byUserId: "88888888-8888-4888-8888-888888888888",
  summary: "mon 09:00-12:00",
  atUtc: "2026-12-31T08:00:00Z",
  ...over,
});
