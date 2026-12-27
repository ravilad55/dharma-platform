import { useQuery } from "@tanstack/react-query";
import { useMemo } from "react";

import { getMenuAsAdmin, partnerMenuApi } from "./api";

// Below the root of all food data, so that every food change reads the menu again.
export const menuKeys = {
  own: (outletId: string) => ["food", "partner", "menu", outletId] as const,
  admin: (outletId: string) => ["food", "admin", "menu", outletId] as const,
};

export function usePartnerMenuApi(outletId: string) {
  return useMemo(() => partnerMenuApi(outletId), [outletId]);
}

export function useOwnMenu(outletId: string) {
  const api = usePartnerMenuApi(outletId);
  return useQuery({
    queryKey: menuKeys.own(outletId),
    queryFn: ({ signal }) => api.get(signal),
  });
}

export function useMenuAsAdmin(outletId: string) {
  return useQuery({
    queryKey: menuKeys.admin(outletId),
    queryFn: ({ signal }) => getMenuAsAdmin(outletId, signal),
  });
}
