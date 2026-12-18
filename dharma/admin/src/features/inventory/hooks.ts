import { keepPreviousData, useQuery } from "@tanstack/react-query";

import type { ProductScope } from "@/features/catalog/types";
import { shopAdminApi } from "@/features/shops/api";
import { shopKeys } from "@/features/shops/hooks";

import { inventoryApi } from "./api";
import type { MovementQuery } from "./types";

export const inventoryKeys = {
  root: ["inventory"] as const,
  detail: (scope: ProductScope, productId: string) =>
    ["inventory", "detail", scope, productId] as const,
  movements: (scope: ProductScope, productId: string, query: MovementQuery) =>
    ["inventory", "movements", scope, productId, query] as const,
};

/**
 * The stock of one product with its ETag. The ETag stays in the query cache next to the data it
 * belongs to, ready for the stock-changing operations of a later part.
 */
export function useInventoryDetail(scope: ProductScope, productId: string) {
  return useQuery({
    queryKey: inventoryKeys.detail(scope, productId),
    queryFn: ({ signal }) => inventoryApi.get(scope, productId, signal),
  });
}

export function useInventoryMovements(
  scope: ProductScope,
  productId: string,
  query: MovementQuery,
) {
  return useQuery({
    queryKey: inventoryKeys.movements(scope, productId, query),
    queryFn: ({ signal }) => inventoryApi.listMovements(scope, productId, query, signal),
    placeholderData: keepPreviousData,
  });
}

/**
 * Whether a stock change needs a note: an administrator changing a partner-operated shop's stock must explain
 * it, because the owner reads it (doc 28 §6.3). The inventory answers do not say who runs the shop, so an
 * administrator's form reads the shop (`GET /admin/shops/{id}`). A shop owner works in their own shop and
 * never needs it. Until the shop is known the note stays optional here; the server decides under the shop's
 * lock in any case, and its answer lands on the note field.
 */
export function useNoteRequirement(scope: ProductScope, shopId: string) {
  const shop = useQuery({
    queryKey: shopKeys.detail(shopId),
    queryFn: ({ signal }) => shopAdminApi.get(shopId, signal),
    enabled: scope.kind === "admin",
  });
  return {
    noteRequired: scope.kind === "admin" && shop.data?.operatedBy === "partner",
    /** Only for administrators: the shop's operating type is still being read, or could not be read. */
    unknown: scope.kind === "admin" && shop.data === undefined,
  };
}
