import { useQuery } from "@tanstack/react-query";

import { panditKeys } from "../hooks";
import { scheduleAdminApi, scheduleApi, type ScheduleSide } from "./api";
import type { CheckQuery } from "./types";

/** Below the key of all Pandits, so that every change of a Pandit reads the schedule again as well. */
const keys = {
  schedule: (side: ScheduleSide, id: string) => [...panditKeys.root, "schedule", side, id] as const,
  history: (id: string) => [...panditKeys.root, "schedule-history", id] as const,
  change: (id: string, version: number) =>
    [...panditKeys.root, "schedule-history", id, version] as const,
  check: (id: string, query: CheckQuery | null) =>
    [...panditKeys.root, "schedule-check", id, query] as const,
};

/** Administrators and Pandits change the same schedule, so a page always asks again when it opens. */
const latest = { staleTime: 0 };

export function useSchedule(side: ScheduleSide, panditId: string) {
  return useQuery({
    ...latest,
    queryKey: keys.schedule(side, panditId),
    queryFn: ({ signal }) => scheduleApi.get(side, panditId, signal),
  });
}

export function useScheduleHistory(panditId: string) {
  return useQuery({
    ...latest,
    queryKey: keys.history(panditId),
    queryFn: ({ signal }) => scheduleAdminApi.listHistory(panditId, signal),
  });
}

export function useScheduleChange(panditId: string, version: number) {
  return useQuery({
    queryKey: keys.change(panditId, version),
    queryFn: ({ signal }) => scheduleAdminApi.getChange(panditId, version, signal),
  });
}

/** Asks only once there is a question. Any change of the Pandit asks it again. */
export function useScheduleCheck(panditId: string, query: CheckQuery | null) {
  return useQuery({
    ...latest,
    queryKey: keys.check(panditId, query),
    queryFn: ({ signal }) => scheduleAdminApi.check(panditId, query!, signal),
    enabled: query !== null,
  });
}
