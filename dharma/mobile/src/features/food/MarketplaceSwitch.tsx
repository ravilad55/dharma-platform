import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";

import { borderRadius, colors, LineIcon, type LineIconName, spacing, typography } from "../../design-system";
import { foodOrdersRoute } from "./foodRoutes";

type Side = "samagri" | "food";
const sides: { id: Side; label: string; icon: LineIconName }[] = [
  { id: "samagri", label: "Pooja Samagri", icon: "diya" },
  { id: "food", label: "Food", icon: "bowl" },
];

/** At the top of both homes. Food lies on top of Home in the stack, so Home keeps its scroll position and the phone's back button leads there. */
export const MarketplaceSwitch = ({ active }: { active: Side }) => (
  <Switch active={active} testID="marketplace-switch" onOpen={(side) => (side === "food" ? router.navigate("/(protected)/food") : router.dismissTo("/(protected)/home"))} />
);

/** At the top of both lists of orders, in the same way: that of food lies on top of the tab Orders. */
export const OrdersSwitch = ({ active }: { active: Side }) => (
  <Switch active={active} testID="orders-switch" onOpen={(side) => (side === "food" ? router.navigate(foodOrdersRoute) : router.dismissTo("/(protected)/orders"))} />
);

function Switch({ active, testID, onOpen }: { active: Side; testID: string; onOpen: (side: Side) => void }) {
  const open = (side: Side) => {
    if (side !== active) onOpen(side);
  };
  return (
    <View style={styles.row} testID={testID}>
      {sides.map(({ id, label, icon }) => {
        const selected = id === active;
        return (
          <Pressable key={id} testID={`switch-${id}`} accessibilityRole="button" accessibilityLabel={label} accessibilityState={{ selected }} aria-selected={selected} onPress={() => open(id)} style={({ pressed }) => [styles.side, selected && styles.selected, pressed && !selected && styles.pressed]}>
            <LineIcon name={icon} size={20} color={selected ? colors.white : colors.textOnSoft} />
            <Text style={[styles.label, selected && styles.selectedLabel]}>{label}</Text>
          </Pressable>
        );
      })}
    </View>
  );
}

const styles = StyleSheet.create({
  row: { flexDirection: "row", gap: spacing.xs, marginHorizontal: spacing.md, marginBottom: 12, padding: spacing.xs, borderRadius: borderRadius.lg, backgroundColor: colors.warmCreamLight },
  side: { flex: 1, minHeight: 44, flexDirection: "row", alignItems: "center", justifyContent: "center", gap: spacing.sm, paddingHorizontal: spacing.sm, borderRadius: borderRadius.md },
  selected: { backgroundColor: colors.primary },
  pressed: { opacity: 0.7 },
  label: { ...typography.buttonSmall, flexShrink: 1, color: colors.textOnSoft },
  selectedLabel: { color: colors.white },
});
