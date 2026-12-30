import { apiClient } from "@/api/client";
import { ifMatch } from "@/features/catalog/api";

import type {
  FoodOrder,
  FoodOrderListQuery,
  FoodOrderPage,
  FoodOrderRef,
  FoodOrderScope,
  FoodOrderStep,
  FoodOrderStepInput,
  KitchenBoard,
} from "./types";

const segment = encodeURIComponent;

async function get<T>(url: string, signal?: AbortSignal, params?: object): Promise<T> {
  return (await apiClient.get<T>(url, { signal, params })).data;
}

const outletUrl = (outletId: string) => `/partner/food/outlets/${segment(outletId)}`;

export const foodOrderApi = {
  list: (scope: FoodOrderScope, query: FoodOrderListQuery, signal?: AbortSignal) =>
    scope.kind === "partner"
      ? get<FoodOrderPage>(
          `/partner/food/businesses/${segment(scope.businessId)}/orders`,
          signal,
          query,
        )
      : get<FoodOrderPage>("/admin/food/orders", signal, {
          businessId: scope.businessId,
          ...query,
        }),
  /** Without an outlet it is the view of administrators. */
  get: (orderId: string, outletId: string | null, signal?: AbortSignal) =>
    get<FoodOrder>(
      outletId === null
        ? `/admin/food/orders/${segment(orderId)}`
        : `${outletUrl(outletId)}/orders/${segment(orderId)}`,
      signal,
    ),
  kitchen: (outletId: string, signal?: AbortSignal) =>
    get<KitchenBoard>(`${outletUrl(outletId)}/kitchen`, signal),
  /**
   * One step. The server recognises the same step of the same person on the same version, so sending it
   * again after a lost answer changes nothing.
   */
  step: async (order: FoodOrderRef, step: FoodOrderStep, input?: FoodOrderStepInput) =>
    (
      await apiClient.post<FoodOrder>(
        `${outletUrl(order.outletId)}/orders/${segment(order.id)}/${step.replaceAll("_", "-")}`,
        input,
        ifMatch(order.version),
      )
    ).data,
};
