import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";

import { accessControlApi } from "@/features/access-control/api";
import type { AdminUser } from "@/features/access-control/types";

import { foodAdminApi, foodPartnerApi } from "./api";
import type { FoodBusinessQuery } from "./types";

export const foodKeys = {
  root: ["food"] as const,
  businesses: (query: FoodBusinessQuery) => ["food", "admin", "businesses", query] as const,
  withoutOwner: ["food", "admin", "without-owner"] as const,
  business: (id: string) => ["food", "admin", "business", id] as const,
  members: (businessId: string) => ["food", "admin", "members", businessId] as const,
  outlets: (businessId: string) => ["food", "admin", "outlets", businessId] as const,
  outlet: (id: string) => ["food", "admin", "outlet", id] as const,
  ownBusinesses: ["food", "partner", "businesses"] as const,
  ownOutlets: (businessId: string) => ["food", "partner", "outlets", businessId] as const,
  ownOutlet: (id: string) => ["food", "partner", "outlet", id] as const,
};

export function useFoodBusinesses(query: FoodBusinessQuery) {
  return useQuery({
    queryKey: foodKeys.businesses(query),
    queryFn: ({ signal }) => foodAdminApi.listBusinesses(query, signal),
    // As for shops: an empty page must not stand in for an answer that has not arrived yet.
    placeholderData: (previous) => (previous?.items.length ? previous : undefined),
  });
}

export function useBusinessesWithoutOwner() {
  return useQuery({
    queryKey: foodKeys.withoutOwner,
    queryFn: ({ signal }) => foodAdminApi.listWithoutOwner(signal),
  });
}

export function useFoodBusiness(id: string) {
  return useQuery({
    queryKey: foodKeys.business(id),
    queryFn: ({ signal }) => foodAdminApi.getBusiness(id, signal),
  });
}

export function useFoodMembers(businessId: string) {
  return useQuery({
    queryKey: foodKeys.members(businessId),
    queryFn: ({ signal }) => foodAdminApi.listMembers(businessId, signal),
  });
}

export function useFoodOutlets(businessId: string) {
  return useQuery({
    queryKey: foodKeys.outlets(businessId),
    queryFn: ({ signal }) => foodAdminApi.listOutlets(businessId, signal),
  });
}

export function useFoodOutlet(id: string) {
  return useQuery({
    queryKey: foodKeys.outlet(id),
    queryFn: ({ signal }) => foodAdminApi.getOutlet(id, signal),
  });
}

/**
 * Names for members. The member API returns account ids only, and accounts cannot be read by id, so one
 * page of accounts is matched. An account that is not on it is shown with its id.
 */
export function useAccountNames() {
  return useQuery({
    queryKey: ["food-accounts"] as const,
    queryFn: async ({ signal }) => {
      const users = await accessControlApi.getUsers(
        { sort: "name", page: 1, pageSize: 100 },
        signal,
      );
      return new Map<string, AdminUser>(users.items.map((user) => [user.id, user]));
    },
  });
}

export function useOwnFoodBusinesses() {
  return useQuery({
    queryKey: foodKeys.ownBusinesses,
    queryFn: ({ signal }) => foodPartnerApi.listBusinesses(signal),
  });
}

/** Only for a business of the list above; without one nothing is requested. */
export function useOwnFoodOutlets(businessId: string | undefined) {
  return useQuery({
    queryKey: foodKeys.ownOutlets(businessId ?? ""),
    queryFn: ({ signal }) => foodPartnerApi.listOutlets(businessId!, signal),
    enabled: businessId !== undefined,
  });
}

export function useOwnFoodOutlet(id: string) {
  return useQuery({
    queryKey: foodKeys.ownOutlet(id),
    queryFn: ({ signal }) => foodPartnerApi.getOutlet(id, signal),
  });
}

/**
 * Any change of food data. All food data is read again afterwards, also after a refusal: a decision on a
 * business changes its outlets, and after a 412 or a revoked membership the screen must show the latest.
 */
export function useFoodChange<TVariables, TResult>(
  change: (variables: TVariables) => Promise<TResult>,
) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: change,
    onSettled: () => queryClient.invalidateQueries({ queryKey: foodKeys.root }),
  });
}
