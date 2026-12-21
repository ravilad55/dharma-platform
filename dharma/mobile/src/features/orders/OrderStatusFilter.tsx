import React from "react";
import { ScrollView, StyleSheet } from "react-native";

import { Chip, spacing } from "../../design-system";
import { orderStatusFilters } from "./orderStatus";

/** All orders, or those with one of the statuses that the server knows. */
export function OrderStatusFilter({ selected, onSelect }: { selected: number | null; onSelect: (status: number | null) => void }) {
  return (
    <ScrollView horizontal showsHorizontalScrollIndicator={false} style={styles.bar} contentContainerStyle={styles.content} testID="order-filters">
      {[{ status: null, label: "All" }, ...orderStatusFilters].map(({ status, label }) => {
        const active = status === selected;
        return (
          <Chip key={label} testID={`order-filter-${status ?? "all"}`} label={label} accessibilityLabel={status === null ? "All orders" : `Only ${label} orders`} selected={active} onPress={() => onSelect(status)} />
        );
      })}
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  bar: { flexGrow: 0, flexShrink: 0 },
  content: { gap: spacing.sm, paddingHorizontal: spacing.md, paddingBottom: spacing.sm },
});
