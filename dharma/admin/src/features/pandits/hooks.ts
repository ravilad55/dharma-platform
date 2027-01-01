import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";

import { panditAdminApi, panditPartnerApi } from "./api";
import type { PanditQuery } from "./types";

export const panditKeys = {
  root: ["pandits"] as const,
  list: (query: PanditQuery) => ["pandits", "list", query] as const,
  one: (id: string) => ["pandits", "one", id] as const,
  verifications: (id: string) => ["pandits", "verifications", id] as const,
  members: (id: string) => ["pandits", "members", id] as const,
  own: ["pandits", "own"] as const,
};

/** Status and verification decide about free times, so these two always ask again when a page opens. */
const latest = { staleTime: 0 };

export function usePandits(query: PanditQuery) {
  return useQuery({
    queryKey: panditKeys.list(query),
    queryFn: ({ signal }) => panditAdminApi.list(query, signal),
    // An empty page must not stand in for an answer that has not arrived yet.
    placeholderData: (previous) => (previous?.items.length ? previous : undefined),
  });
}

export function usePandit(id: string) {
  return useQuery({
    ...latest,
    queryKey: panditKeys.one(id),
    queryFn: ({ signal }) => panditAdminApi.get(id, signal),
  });
}

export function usePanditVerifications(id: string) {
  return useQuery({
    queryKey: panditKeys.verifications(id),
    queryFn: ({ signal }) => panditAdminApi.listVerifications(id, signal),
  });
}

export function usePanditMembers(id: string) {
  return useQuery({
    queryKey: panditKeys.members(id),
    queryFn: ({ signal }) => panditAdminApi.listMembers(id, signal),
  });
}

export function useOwnPandits() {
  return useQuery({
    ...latest,
    queryKey: panditKeys.own,
    queryFn: ({ signal }) => panditPartnerApi.listOwn(signal),
  });
}

/** Any change. Everything about Pandits is read again afterwards, also after a refusal, so that the screen shows the latest. */
export function usePanditChange<TVariables, TResult>(
  change: (variables: TVariables) => Promise<TResult>,
) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: change,
    onSettled: () => queryClient.invalidateQueries({ queryKey: panditKeys.root }),
  });
}
