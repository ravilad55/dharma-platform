import React from "react";
import { Pressable, ScrollView, StyleSheet, Text } from "react-native";

import { borderRadius, colors, spacing } from "../../design-system";
import { orderStatusFilters } from "./orderStatus";

/** All orders, or those with one of the statuses that the server knows. */
export function OrderStatusFilter({ selected, onSelect }: { selected: number | null; onSelect: (status: number | null) => void }) {
  return (
    <ScrollView horizontal showsHorizontalScrollIndicator={false} style={styles.bar} contentContainerStyle={styles.content} testID="order-filters">
      {[{ status: null, label: "All" }, ...orderStatusFilters].map(({ status, label }) => {
        const active = status === selected;
        return (
          <Pressable
            key={label}
            testID={`order-filter-${status ?? "all"}`}
            accessibilityRole="button"
            accessibilityLabel={status === null ? "All orders" : `Only ${label} orders`}
            accessibilityState={{ selected: active }}
            aria-selected={active}
            onPress={() => onSelect(status)}
            style={[styles.chip, active && styles.active]}
          >
            <Text style={[styles.text, active && styles.activeText]}>{label}</Text>
          </Pressable>
        );
      })}
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  bar: { flexGrow: 0, flexShrink: 0 },
  content: { gap: spacing.sm, paddingHorizontal: spacing.md, paddingBottom: spacing.sm },
  chip: { minHeight: 44, justifyContent: "center", paddingHorizontal: spacing.md, borderRadius: borderRadius.full, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.white },
  active: { backgroundColor: colors.primary, borderColor: colors.primary },
  text: { fontFamily: "Inter", color: colors.text, fontSize: 14, fontWeight: "600" },
  activeText: { color: colors.white },
});
