import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";

import { usePermission } from "@/components/usePermission";
import { PortalRole } from "@/features/auth/roles";
import { productAdminApi } from "@/features/catalog/api";

import { poojaApi, poojaCategoryApi } from "./api";
import type { PoojaQuery } from "./types";

export const poojaKeys = {
  root: ["poojas"] as const,
  list: (query: PoojaQuery) => ["poojas", "list", query] as const,
  one: (id: string) => ["poojas", "one", id] as const,
  revisions: (id: string) => ["poojas", "revisions", id] as const,
  history: (id: string) => ["poojas", "history", id] as const,
  categories: ["poojas", "categories"] as const,
  products: (search: string) => ["poojas", "products", search] as const,
};

/**
 * Writers and approvers work on the same Poojas in turn, so every page asks again when it opens
 * instead of showing what it loaded within the portal's usual 30 seconds.
 */
const latest = { staleTime: 0 };

/** Approving and publishing is a permission of its own. Being an administrator is not enough. */
export function useIsContentApprover(): boolean {
  return usePermission([PortalRole.ContentApprover]);
}

export function usePoojas(query: PoojaQuery) {
  return useQuery({
    ...latest,
    queryKey: poojaKeys.list(query),
    queryFn: ({ signal }) => poojaApi.list(query, signal),
    // An empty page must not stand in for an answer that has not arrived yet.
    placeholderData: (previous) => (previous?.items.length ? previous : undefined),
  });
}

export function usePooja(id: string) {
  return useQuery({
    ...latest,
    queryKey: poojaKeys.one(id),
    queryFn: ({ signal }) => poojaApi.get(id, signal),
  });
}

export function usePoojaRevisions(id: string) {
  return useQuery({
    ...latest,
    queryKey: poojaKeys.revisions(id),
    queryFn: ({ signal }) => poojaApi.listRevisions(id, signal),
  });
}

export function usePoojaHistory(id: string) {
  return useQuery({
    ...latest,
    queryKey: poojaKeys.history(id),
    queryFn: ({ signal }) => poojaApi.listHistory(id, signal),
  });
}

export function usePoojaCategories() {
  return useQuery({
    ...latest,
    queryKey: poojaKeys.categories,
    queryFn: ({ signal }) => poojaCategoryApi.list(signal),
  });
}

export const productResultSize = 20;

/** Active products of the shop, looked up with the shop's own list. Nothing of it is copied here. */
export function useShopProducts(search: string) {
  return useQuery({
    queryKey: poojaKeys.products(search),
    queryFn: ({ signal }) =>
      productAdminApi.list(
        { kind: "admin" },
        {
          search: search || undefined,
          status: "active",
          sort: "name",
          page: 1,
          pageSize: productResultSize,
        },
        signal,
      ),
  });
}

/** Any change. Everything about Poojas is read again afterwards, also after a refusal, so that the screen shows the latest. */
export function usePoojaChange<TVariables, TResult>(
  change: (variables: TVariables) => Promise<TResult>,
) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: change,
    onSettled: () => queryClient.invalidateQueries({ queryKey: poojaKeys.root }),
  });
}
