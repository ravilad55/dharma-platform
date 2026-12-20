import { useCallback } from "react";
import { router } from "expo-router";

import type { TabName } from "../design-system";

const tabRoutes = {
  home: "/(protected)/home",
  categories: "/(protected)/categories",
  cart: "/(protected)/cart",
  orders: "/(protected)/orders",
  profile: "/(protected)/profile",
} as const satisfies Record<TabName, string>;

/**
 * The bottom tabs. Home stays at the bottom of the stack and keeps its scroll position; another tab lies on top of it and is replaced by the
 * next one, so the system's back button always leads to Home and never through every tab that was opened.
 */
export function useTabNavigation(currentTab: TabName) {
  return useCallback(
    (tab: TabName) => {
      if (tab === currentTab) return;
      if (tab === "home") router.dismissTo(tabRoutes.home);
      else if (currentTab === "home") router.navigate(tabRoutes[tab]);
      else router.replace(tabRoutes[tab]);
    },
    [currentTab]
  );
}
