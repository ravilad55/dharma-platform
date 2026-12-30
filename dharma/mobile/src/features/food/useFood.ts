import { useCallback } from "react";
import { AppState } from "react-native";
import { useFocusEffect } from "expo-router";
import { type QueryKey, useInfiniteQuery, useQuery, useQueryClient } from "@tanstack/react-query";

import { getErrorStatus } from "../../api/errors";
import { type FoodKind, type FoodOutlet, type FoodService, getFoodDish, getFoodMenu, getFoodOutlet, getFoodOutlets, getFoodServiceability } from "../../api/food";

/** Together with the 30 seconds that the server keeps its data, a change is seen after about a minute and a half at most. */
export const FOOD_STALE_MS = 30_000;
export const FOOD_REFRESH_MS = 60_000;

export const foodQuerySettings = {
  staleTime: FOOD_STALE_MS,
  // Data of a closed screen are forgotten after a minute.
  gcTime: FOOD_REFRESH_MS,
  // Without a connection the request must fail, so that the screen can say so. By default it would wait in a browser.
  networkMode: "always" as const,
  // Asking again helps after a network or server failure, not after a refusal.
  retry: (failures: number, error: unknown) => failures < 1 && (getErrorStatus(error) ?? 500) >= 500,
  retryDelay: 700,
};

export const foodKeys = {
  outlets: ["food", "outlets"] as const,
  outlet: (outletId: string) => ["food", "outlet", outletId] as const,
  dish: (outletId: string, itemId: string) => ["food", "dish", outletId, itemId] as const,
};

export type FoodFilters = { kind: FoodKind | null; services: FoodService[]; openNow: boolean; deliversToPin: boolean };
export const noFilters: FoodFilters = { kind: null, services: [], openNow: false, deliversToPin: false };

export const SEARCH_MIN = 2;
export const SEARCH_MAX = 100;
/** At most what the server accepts. Half an emoji at the end could not be sent. */
export const limitSearch = (text: string) => text.slice(0, SEARCH_MAX).replace(/[\uD800-\uDBFF]$/, "");

/** The list in the order of the server. Another search, filter or PIN code is another query: its predecessor is cancelled, and a late answer cannot appear. */
export function useFoodOutlets({ search, filters, pin, enabled }: { search: string; filters: FoodFilters; pin: string | null; enabled: boolean }) {
  const term = search.trim();
  const request = {
    search: term.length >= SEARCH_MIN ? term : undefined,
    kind: filters.kind ?? undefined,
    service: filters.services.length ? [...filters.services].sort() : undefined,
    openNow: filters.openNow || undefined,
    pin: pin ?? undefined,
    // Without a PIN code the server would refuse it.
    deliversToPin: (filters.deliversToPin && pin !== null) || undefined,
  };
  const query = useInfiniteQuery({
    ...foodQuerySettings,
    queryKey: [...foodKeys.outlets, request],
    queryFn: ({ pageParam, signal }) => getFoodOutlets({ ...request, page: pageParam }, signal),
    initialPageParam: 1,
    getNextPageParam: (last) => (last.items.length > 0 && last.page * last.pageSize < last.totalCount ? last.page + 1 : undefined),
    enabled,
  });
  // The order depends on the time, so an outlet can move from one page to the next.
  const outlets = [...new Map((query.data?.pages ?? []).flatMap((page) => page.items).map((outlet): [string, FoodOutlet] => [outlet.id, outlet])).values()];
  return { query, outlets, totalCount: query.data?.pages.at(-1)?.totalCount ?? 0 };
}

export function useFoodOutlet(outletId: string, pin: string | null) {
  const outlet = useQuery({ ...foodQuerySettings, queryKey: [...foodKeys.outlet(outletId), "details"], queryFn: ({ signal }) => getFoodOutlet(outletId, signal) });
  const menu = useQuery({ ...foodQuerySettings, queryKey: [...foodKeys.outlet(outletId), "menu"], queryFn: ({ signal }) => getFoodMenu(outletId, signal) });
  const serviceability = useQuery({
    ...foodQuerySettings,
    queryKey: [...foodKeys.outlet(outletId), "serviceability", pin],
    queryFn: ({ signal }) => getFoodServiceability(outletId, pin!, signal),
    enabled: pin !== null,
  });
  return { outlet, menu, serviceability };
}

export const useFoodDish = (outletId: string, itemId: string) =>
  useQuery({ ...foodQuerySettings, queryKey: foodKeys.dish(outletId, itemId), queryFn: ({ signal }) => getFoodDish(outletId, itemId, signal) });

/** Loads old data of the visible screen again: when it is shown again, when the app comes back to the front, and every minute, or as often as `every` says. */
export function useKeepFresh(queryKey: QueryKey, every = FOOD_REFRESH_MS) {
  const queryClient = useQueryClient();
  const id = JSON.stringify(queryKey);
  useFocusEffect(
    useCallback(() => {
      const refresh = () => void queryClient.refetchQueries({ queryKey: JSON.parse(id) as QueryKey, type: "active", stale: true }, { cancelRefetch: false });
      refresh();
      const timer = setInterval(() => {
        if (AppState.currentState !== "background") refresh();
      }, every);
      const subscription = AppState.addEventListener("change", (state) => {
        if (state === "active") refresh();
      });
      return () => {
        clearInterval(timer);
        subscription.remove();
      };
    }, [queryClient, id, every])
  );
}

export type FoodProblem = "missing" | "busy" | "offline" | "failed";

/** Never the text of the error itself: it can hold the address of the request, and with it the PIN code. */
export function problemOf(error: unknown): FoodProblem | null {
  if (!error) return null;
  const status = getErrorStatus(error);
  if (status === undefined) return "offline";
  return status === 404 ? "missing" : status === 429 ? "busy" : "failed";
}

export const problemText: Record<Exclude<FoodProblem, "missing">, string> = {
  busy: "Too many requests. Please try again shortly.",
  offline: "Please check your connection.",
  failed: "Please try again in a moment.",
};
