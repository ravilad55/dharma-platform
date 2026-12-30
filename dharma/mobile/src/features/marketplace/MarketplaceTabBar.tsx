import React from "react";
import { useQuery } from "@tanstack/react-query";

import { getCart } from "../../api/cart";
import { BottomTabBar, type TabName } from "../../design-system";
import { useTabNavigation } from "../../hooks/useTabNavigation";

/** The bottom tabs with the number of units in the customer's cart. A tap on the active tab does nothing, unless the screen is not the tab's first one. */
export function MarketplaceTabBar({ activeTab, onActiveTabPress }: { activeTab: TabName; onActiveTabPress?: () => void }) {
  const onTabPress = useTabNavigation(activeTab);
  const cart = useQuery({ queryKey: ["cart"], queryFn: getCart });
  return <BottomTabBar activeTab={activeTab} cartCount={cart.data?.itemCount ?? 0} onTabPress={(tab) => (tab === activeTab && onActiveTabPress ? onActiveTabPress() : onTabPress(tab))} />;
}
