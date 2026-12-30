import { useQuery } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useLocation } from "react-router";

import { foodKeys } from "../hooks";
import { foodOrderApi } from "./api";
import type { FoodOrderListQuery, FoodOrderScope } from "./types";

/**
 * How often the pages ask again while they are visible. There is no connection that the server could use
 * to say that an order has arrived (doc 38 §7).
 */
export const refreshEvery = 15_000;

/** Below the key of all food data, so that every change of food data reads the orders again. */
const orderKeys = {
  list: (scope: FoodOrderScope, query: FoodOrderListQuery) =>
    [...foodKeys.root, "orders", "list", scope, query] as const,
  order: (orderId: string, outletId: string | null) =>
    [...foodKeys.root, "orders", "order", outletId, orderId] as const,
  kitchen: (outletId: string) => [...foodKeys.root, "orders", "kitchen", outletId] as const,
};

/** Orders change by themselves, so what was read before is never good enough. */
const live = {
  staleTime: 0,
  refetchInterval: refreshEvery,
  refetchOnWindowFocus: true,
} as const;

export function useFoodOrders(scope: FoodOrderScope, query: FoodOrderListQuery) {
  return useQuery({
    queryKey: orderKeys.list(scope, query),
    queryFn: ({ signal }) => foodOrderApi.list(scope, query, signal),
    // While another filter loads. An empty page must not stand in for an answer that has not arrived.
    placeholderData: (previous, previousQuery) => {
      const before = previousQuery?.queryKey[3];
      return previous?.items.length && before?.businessId === scope.businessId
        ? previous
        : undefined;
    },
    ...live,
  });
}

export function useFoodOrder(orderId: string, outletId: string | null) {
  return useQuery({
    queryKey: orderKeys.order(orderId, outletId),
    queryFn: ({ signal }) => foodOrderApi.get(orderId, outletId, signal),
    ...live,
  });
}

export function useKitchen(outletId: string | undefined) {
  return useQuery({
    queryKey: orderKeys.kitchen(outletId ?? ""),
    queryFn: ({ signal }) => foodOrderApi.kitchen(outletId!, signal),
    enabled: outletId !== undefined,
    ...live,
  });
}

/**
 * The time on the clock of the server, renewed every second. A tablet in a kitchen may be minutes off,
 * and the time to accept is short.
 */
export function useServerNow(asOf: string, receivedAt: number): number {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, []);
  // An answer that has just arrived can be newer than the last tick.
  return new Date(asOf).getTime() + Math.max(0, now - receivedAt);
}

/** The filters with which the list was left, if the order was opened from it. */
export function useListAddress(): string {
  const state = useLocation().state as { from?: unknown } | null;
  return typeof state?.from === "string" && state.from.startsWith("?") ? state.from : "";
}
