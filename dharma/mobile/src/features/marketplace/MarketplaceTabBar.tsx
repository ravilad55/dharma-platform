import React from "react";
import { useQuery } from "@tanstack/react-query";

import { getCart } from "../../api/cart";
import { BottomTabBar, type TabName } from "../../design-system";
import { useTabNavigation } from "../../hooks/useTabNavigation";

/** The bottom tabs with the number of units in the customer's cart. */
export function MarketplaceTabBar({ activeTab }: { activeTab: TabName }) {
  const onTabPress = useTabNavigation(activeTab);
  const cart = useQuery({ queryKey: ["cart"], queryFn: getCart });
  return <BottomTabBar activeTab={activeTab} cartCount={cart.data?.itemCount ?? 0} onTabPress={onTabPress} />;
}
