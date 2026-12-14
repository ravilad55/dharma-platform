import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";

import { accessControlApi } from "./api";
import type { AdminUserQuery, RoleChange } from "./types";

export const accessControlKeys = {
  usersRoot: ["access-control", "users"] as const,
  users: (query: AdminUserQuery) => ["access-control", "users", query] as const,
};

export function useAdminUsers(query: AdminUserQuery) {
  return useQuery({
    queryKey: accessControlKeys.users(query),
    queryFn: ({ signal }) => accessControlApi.getUsers(query, signal),
    placeholderData: keepPreviousData,
  });
}

/** Role change; the user list is refetched afterwards whether it succeeded or not (e.g. 412). */
export function useChangeRole() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (change: RoleChange) => accessControlApi.changeRole(change),
    onSettled: () => queryClient.invalidateQueries({ queryKey: accessControlKeys.usersRoot }),
  });
}
