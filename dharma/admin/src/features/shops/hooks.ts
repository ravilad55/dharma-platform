import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";

import { catalogKeys } from "@/features/catalog/hooks";

import { shopAdminApi, type VersionedShop } from "./api";
import type {
  CreateShopInput,
  ShopDeactivationInput,
  ShopDetail,
  ShopListQuery,
  ShopOwnershipInput,
  ShopProfileInput,
} from "./types";

export const shopKeys = {
  root: ["shops"] as const,
  list: (query: ShopListQuery) => ["shops", "list", query] as const,
  detail: (id: string) => ["shops", "detail", id] as const,
};

/**
 * Keeps the current rows on screen while the next page or filter loads. An empty page is not kept:
 * "No shops found" must not stand in for an answer that has not arrived yet.
 */
export function useShopList(query: ShopListQuery) {
  return useQuery({
    queryKey: shopKeys.list(query),
    queryFn: ({ signal }) => shopAdminApi.list(query, signal),
    placeholderData: (previous) => (previous?.items.length ? previous : undefined),
  });
}

export function useShopDetail(id: string) {
  return useQuery({
    queryKey: shopKeys.detail(id),
    queryFn: ({ signal }) => shopAdminApi.get(id, signal),
  });
}

/**
 * The shop an edit form is filled from, read fresh each time the form opens. It is kept outside
 * `shopKeys.root` on purpose: a background refresh must not replace what the administrator is
 * typing. Only an explicit reload (after a 412) does.
 */
export function useShopForEditing(id: string) {
  return useQuery({
    queryKey: ["shop-editing", id] as const,
    queryFn: ({ signal }) => shopAdminApi.get(id, signal),
    staleTime: Infinity,
    gcTime: 0,
    refetchOnReconnect: false,
  });
}

/** Reads the latest version of a shop after a 412, so the change can be tried again on it. */
export function useReloadShop() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) =>
      queryClient.fetchQuery({
        queryKey: shopKeys.detail(id),
        queryFn: ({ signal }) => shopAdminApi.get(id, signal),
        staleTime: 0,
      }),
  });
}

/**
 * A shop change also changes what the product pages show (shop names, inactive shops, the shop
 * filter), so every shop change refreshes shop and catalog data, whether it succeeded or not (after
 * a 412 the list shows the latest).
 */
function useShopMutation<TVariables>(mutationFn: (variables: TVariables) => Promise<ShopDetail>) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn,
    onSettled: () =>
      Promise.all([
        queryClient.invalidateQueries({ queryKey: shopKeys.root }),
        queryClient.invalidateQueries({ queryKey: catalogKeys.root }),
      ]),
  });
}

export function useCreateShop() {
  return useShopMutation((input: CreateShopInput) => shopAdminApi.create(input));
}

export function useUpdateShop() {
  return useShopMutation(({ shop, input }: { shop: VersionedShop; input: ShopProfileInput }) =>
    shopAdminApi.update(shop, input),
  );
}

export function useActivateShop() {
  return useShopMutation((shop: VersionedShop) => shopAdminApi.activate(shop));
}

export function useDeactivateShop() {
  return useShopMutation(({ shop, input }: { shop: VersionedShop; input: ShopDeactivationInput }) =>
    shopAdminApi.deactivate(shop, input),
  );
}

export function useChangeShopOwnership() {
  return useShopMutation(({ shop, input }: { shop: VersionedShop; input: ShopOwnershipInput }) =>
    shopAdminApi.changeOwnership(shop, input),
  );
}
