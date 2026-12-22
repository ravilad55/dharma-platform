import { apiClient } from "@/api/client";
import type { PagedResult } from "@/api/types";

import type {
  CancellationInput,
  OrderActionName,
  OrderActionResult,
  OrderDetail,
  OrderFilter,
  OrderListItem,
  OrderListQuery,
  OrderScope,
  OrderSummary,
} from "./types";

export function ordersUrl(scope: OrderScope, suffix = ""): string {
  const base =
    scope.kind === "admin"
      ? "/admin/orders"
      : `/partner/shops/${encodeURIComponent(scope.shopId)}/orders`;
  return `${base}${suffix}`;
}

function filterParams(scope: OrderScope, filter: OrderFilter) {
  return {
    search: filter.search || undefined,
    from: filter.from || undefined,
    to: filter.to || undefined,
    // The shop of an owner is in the route; the filter exists for administrators only.
    shopId: (scope.kind === "admin" && filter.shopId) || undefined,
  };
}

/** Repository over the staff order endpoints of both roles, chosen by scope. */
export const orderApi = {
  /** One page, newest order first. The server decides the order. */
  async list(
    scope: OrderScope,
    query: OrderListQuery,
    signal?: AbortSignal,
  ): Promise<PagedResult<OrderListItem>> {
    const response = await apiClient.get<PagedResult<OrderListItem>>(ordersUrl(scope), {
      params: {
        ...filterParams(scope, query),
        status: query.status,
        page: query.page,
        pageSize: query.pageSize,
      },
      signal,
    });
    return response.data;
  },

  /** Counts per status over every matching order. The endpoint has no status filter and no pages. */
  async summary(
    scope: OrderScope,
    filter: OrderFilter,
    signal?: AbortSignal,
  ): Promise<OrderSummary> {
    const response = await apiClient.get<OrderSummary>(ordersUrl(scope, "/summary"), {
      params: filterParams(scope, filter),
      signal,
    });
    return response.data;
  },

  async get(scope: OrderScope, orderId: string, signal?: AbortSignal): Promise<OrderDetail> {
    const response = await apiClient.get<OrderDetail>(
      ordersUrl(scope, `/${encodeURIComponent(orderId)}`),
      { signal },
    );
    return response.data;
  },

  /**
   * Sends one action with the version the user saw (If-Match) and its Idempotency-Key. The caller owns the key: the
   * server answers a repetition with the same key, order and body with the first result and does nothing twice.
   */
  async act(
    scope: OrderScope,
    order: Pick<OrderDetail, "id" | "version">,
    action: OrderActionName,
    idempotencyKey: string,
    cancellation?: CancellationInput,
  ): Promise<OrderActionResult> {
    const response = await apiClient.post<OrderActionResult>(
      ordersUrl(scope, `/${encodeURIComponent(order.id)}/${action}`),
      cancellation,
      { headers: { "If-Match": `"${order.version}"`, "Idempotency-Key": idempotencyKey } },
    );
    return response.data;
  },
};
