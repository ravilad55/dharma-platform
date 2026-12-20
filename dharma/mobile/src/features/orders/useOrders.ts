import { useEffect, useMemo } from "react";
import { useInfiniteQuery } from "@tanstack/react-query";

import { getOrders, ordersPageSize, type OrderSummary } from "../../api/orders";
import { useAuthStore } from "../../auth/store";
import { getNextOrdersPageParam } from "./orderPagination";

/**
 * The customer's orders, newest first, all or with one status. The server cannot filter, so with a status the remaining pages are loaded one
 * after the other: otherwise an older order would seem not to exist.
 */
export function useOrders(status: number | null) {
  const signedIn = useAuthStore((state) => state.status === "authenticated");
  const query = useInfiniteQuery({
    queryKey: ["orders"],
    queryFn: ({ pageParam = 1 }) => getOrders({ page: pageParam, pageSize: ordersPageSize }),
    initialPageParam: 1,
    getNextPageParam: getNextOrdersPageParam,
    enabled: signedIn,
  });
  const { data, hasNextPage, isFetching, isError, fetchNextPage } = query;

  // After a failure only the customer starts again.
  const loadsRest = status !== null && hasNextPage && !isError;
  // A fast answer can arrive before "fetching" was ever rendered, so the number of pages also has to start the next request.
  const pageCount = data?.pages.length;
  useEffect(() => {
    if (loadsRest && !isFetching) void fetchNextPage();
  }, [loadsRest, isFetching, pageCount, fetchNextPage]);

  const orders = useMemo(() => {
    // An order that was placed meanwhile moves the others, so one can be on two pages.
    const byId = new Map<string, OrderSummary>();
    for (const order of data?.pages.flatMap((page) => page.items) ?? []) if (!byId.has(order.id)) byId.set(order.id, order);
    return [...byId.values()].filter((order) => status === null || order.status === status);
  }, [data, status]);

  return { query, orders, searching: loadsRest };
}
