import { apiClient } from "@/api/client";
import { ifMatch } from "@/features/catalog/api";

import type {
  CalendarEntry,
  CalendarEntryInput,
  CheckQuery,
  PanditSchedule,
  ScheduleChange,
  ScheduleChangeDetails,
  ScheduleCheck,
  ScheduleSettings,
  WorkingPeriod,
} from "./types";

/** Whose endpoints are used. The server decides who may call them. */
export type ScheduleSide = "admin" | "partner";

const url = (side: ScheduleSide, panditId: string, action = "") =>
  `/${side}/pandits/${encodeURIComponent(panditId)}/schedule${action}`;

type Versioned = Pick<PanditSchedule, "panditId" | "version">;

async function get<T>(path: string, signal?: AbortSignal, params?: object): Promise<T> {
  return (await apiClient.get<T>(path, { signal, params })).data;
}

async function put(
  side: ScheduleSide,
  { panditId, version }: Versioned,
  action: string,
  body: object,
) {
  return (await apiClient.put<PanditSchedule>(url(side, panditId, action), body, ifMatch(version)))
    .data;
}

async function post(
  side: ScheduleSide,
  { panditId, version }: Versioned,
  action: string,
  body?: object,
) {
  return (await apiClient.post<PanditSchedule>(url(side, panditId, action), body, ifMatch(version)))
    .data;
}

/** What administrators and the Pandit can both do. Every change sends the version that was shown. */
export const scheduleApi = {
  get: (side: ScheduleSide, panditId: string, signal?: AbortSignal) =>
    get<PanditSchedule>(url(side, panditId), signal),
  /** Always the whole week. */
  setHours: (side: ScheduleSide, schedule: Versioned, periods: WorkingPeriod[]) =>
    put(side, schedule, "/weekly-hours", { periods }),
  addEntry: (side: ScheduleSide, schedule: Versioned, entry: CalendarEntryInput) =>
    post(side, schedule, "/entries", entry),
  cancelEntry: (side: ScheduleSide, schedule: Versioned, entry: Pick<CalendarEntry, "id">) =>
    post(side, schedule, `/entries/${encodeURIComponent(entry.id)}/cancel`),
};

/** What only administrators can do. */
export const scheduleAdminApi = {
  setSettings: (schedule: Versioned, settings: ScheduleSettings) =>
    put("admin", schedule, "/settings", settings),
  /** Always the whole list. */
  setServiceArea: (schedule: Versioned, postalCodes: string[]) =>
    put("admin", schedule, "/service-area", { postalCodes }),
  /** Always the whole list. */
  setPoojas: (schedule: Versioned, poojaIds: string[]) =>
    put("admin", schedule, "/poojas", { poojaIds }),
  check: (panditId: string, query: CheckQuery, signal?: AbortSignal) =>
    get<ScheduleCheck>(url("admin", panditId, "/check"), signal, query),
  listHistory: (panditId: string, signal?: AbortSignal) =>
    get<ScheduleChange[]>(url("admin", panditId, "/history"), signal),
  getChange: (panditId: string, scheduleVersion: number, signal?: AbortSignal) =>
    get<ScheduleChangeDetails>(url("admin", panditId, `/history/${scheduleVersion}`), signal),
};
