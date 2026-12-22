import { keepPreviousData, type QueryClient, useQuery } from "@tanstack/react-query";

import { inventoryKeys } from "@/features/inventory/hooks";

import { orderApi } from "./api";
import type { OrderFilter, OrderListQuery, OrderScope } from "./types";

export const orderKeys = {
  lists: ["orders", "list"] as const,
  list: (scope: OrderScope, query: OrderListQuery) => ["orders", "list", scope, query] as const,
  summaries: ["orders", "summary"] as const,
  summary: (scope: OrderScope, filter: OrderFilter) =>
    ["orders", "summary", scope, filter] as const,
  detail: (scope: OrderScope, orderId: string) => ["orders", "detail", scope, orderId] as const,
};

export function useOrderList(scope: OrderScope, query: OrderListQuery) {
  return useQuery({
    queryKey: orderKeys.list(scope, query),
    queryFn: ({ signal }) => orderApi.list(scope, query, signal),
    placeholderData: keepPreviousData,
  });
}

/** Counts of other filters are not kept on screen while new ones load: a number must belong to what is chosen. */
export function useOrderSummary(scope: OrderScope, filter: OrderFilter) {
  return useQuery({
    queryKey: orderKeys.summary(scope, filter),
    queryFn: ({ signal }) => orderApi.summary(scope, filter, signal),
  });
}

/**
 * One order with the customer's contact data. The server sends it with `Cache-Control: no-store`; accordingly it is read
 * anew each time and leaves the portal's memory together with the page.
 */
export function orderDetailOptions(scope: OrderScope, orderId: string) {
  return {
    queryKey: orderKeys.detail(scope, orderId),
    queryFn: ({ signal }: { signal: AbortSignal }) => orderApi.get(scope, orderId, signal),
    staleTime: 0,
    gcTime: 0,
  };
}

export function useOrderDetail(scope: OrderScope, orderId: string) {
  return useQuery(orderDetailOptions(scope, orderId));
}

/** After an action: the lists and counts, and the stock, which cancelling and dispatching change. The page reads the order itself. */
export function refreshAfterAction(queryClient: QueryClient): void {
  for (const queryKey of [orderKeys.lists, orderKeys.summaries, inventoryKeys.root]) {
    void queryClient.invalidateQueries({ queryKey });
  }
}
