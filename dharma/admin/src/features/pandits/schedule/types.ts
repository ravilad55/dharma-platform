import type { FoodDay } from "@/features/food/types";

/** Contracts of /api/v1/admin/pandits/{id}/schedule and /api/v1/partner/pandits/{id}/schedule. */

export type Weekday = FoodDay;

/** Clock times in the time zone of the schedule, `09:00`. The end of a day is `24:00`. */
export interface WorkingPeriod {
  day: Weekday;
  from: string;
  until: string;
}

export type EntryKind = "day_off" | "holiday" | "unavailable" | "special_hours";

/** An exception from the weekly hours. Dates are `yyyy-MM-dd`, the last one included. */
export interface CalendarEntry {
  id: string;
  kind: EntryKind;
  firstDate: string;
  lastDate: string;
  /** Only for a part of one day. */
  from: string | null;
  until: string | null;
}
export type CalendarEntryInput = Omit<CalendarEntry, "id">;

export interface PerformedPooja {
  poojaId: string;
  name: string;
  isPublished: boolean;
}

/** On whose side somebody made a change. */
export type ChangedBy = "administrator" | "pandit";

export interface PanditSchedule {
  panditId: string;
  timeZone: string;
  travelBufferMinutes: number;
  periods: WorkingPeriod[];
  /** Those that end today or later. */
  entries: CalendarEntry[];
  serviceArea: string[];
  poojas: PerformedPooja[];
  lastChange: { by: ChangedBy; atUtc: string } | null;
  version: string;
}

export interface ScheduleSettings {
  timeZone: string;
  travelBufferMinutes: number;
}

export type ScheduleAction =
  | "settings_changed"
  | "hours_changed"
  | "entry_added"
  | "entry_cancelled"
  | "service_area_changed"
  | "poojas_changed";

export interface ScheduleChange {
  scheduleVersion: number;
  action: ScheduleAction;
  by: ChangedBy;
  byUserId: string;
  /** For reading. Long lists are cut off in it, with the number of the rest. */
  summary: string;
  atUtc: string;
}

interface BeforeAndAfter<T> {
  before: T[];
  after: T[];
}

/** One change with the whole lists. Null where the change was about something else, or where nothing complete is recorded. */
export interface ScheduleChangeDetails {
  change: ScheduleChange;
  serviceArea: BeforeAndAfter<string> | null;
  poojas: BeforeAndAfter<{ poojaId: string; name: string }> | null;
}

export type CheckReason =
  | "provider_inactive"
  | "not_verified"
  | "no_active_member"
  | "pooja_not_published"
  | "pooja_not_performed"
  | "pin_code_not_served"
  | "outside_booking_window"
  | "no_working_time"
  | "working_time_too_short"
  | "time_reserved";

export interface CheckQuery {
  poojaId: string;
  postalCode: string;
  date: string;
}

export interface ScheduleCheck {
  durationMinutes: number | null;
  requiredPandits: number | null;
  /** With the offset at the place of the ceremony. */
  times: { startsAt: string; endsAt: string }[];
  missing: CheckReason[];
}
