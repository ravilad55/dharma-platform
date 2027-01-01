import type { ChangedBy, CheckReason, EntryKind, ScheduleAction } from "./types";

export const entryKindLabels: Record<EntryKind, string> = {
  day_off: "Day off",
  holiday: "Holiday",
  unavailable: "Unavailable for part of a day",
  special_hours: "Special working hours",
};

export const entryKindMeanings: Record<EntryKind, string> = {
  day_off: "One or more whole days without work.",
  holiday: "The same as a day off, for a holiday or festival.",
  unavailable: "Takes some hours of one day away. The rest of the day stays.",
  special_hours: "Adds working hours on one day.",
};

export const actionLabels: Record<ScheduleAction, string> = {
  settings_changed: "Time zone or travel pause changed",
  hours_changed: "Weekly hours changed",
  entry_added: "Exception added",
  entry_cancelled: "Exception removed",
  service_area_changed: "PIN codes changed",
  poojas_changed: "Poojas changed",
};

export const changedByLabels: Record<ChangedBy, string> = {
  administrator: "Dharma",
  pandit: "Pandit",
};

/** Why there are no times, for administrators, with what can be done about it. */
export const checkReasonLabels: Record<CheckReason, string> = {
  provider_inactive: "The Pandit is not active. Activate the Pandit first.",
  not_verified: "The Pandit is not verified.",
  no_active_member: "No account that can sign in is linked to the Pandit.",
  pooja_not_published: "The Pooja is not published, so customers cannot see it.",
  pooja_not_performed: "The Pooja is not in the list of Poojas of this Pandit.",
  pin_code_not_served: "The PIN code is not in the service area of this Pandit.",
  outside_booking_window:
    "The whole day is too soon or too far ahead. Times are offered from 24 hours to 90 days ahead.",
  no_working_time: "The Pandit does not work on this day.",
  working_time_too_short: "No working time on this day is long enough for the Pooja.",
  time_reserved: "All suitable times are taken by other ceremonies, with the travel pause.",
};
