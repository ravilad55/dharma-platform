import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";

import { colors, LineIcon, spacing, typography } from "../../design-system";
import { formatMinor } from "../../utils/money";
import { itemsText } from "./cartText";
import { foodCartRoute } from "./foodRoutes";
import { useKeepFresh } from "./useFood";
import { foodCartKey, useFoodCart } from "./useFoodCart";

/** The way to the food cart, on every food screen as soon as something is in it. The tab "Cart" stays that of Pooja Samagri. */
export function FoodCartBar() {
  const { data: cart } = useFoodCart();
  useKeepFresh(foodCartKey);
  if (!cart || cart.status === "empty" || !cart.outlet) return null;
  const expired = cart.status === "expired";
  const text = expired ? "Expired" : `${itemsText(cart.itemCount)} · ${formatMinor(cart.subtotalMinor, cart.currency)}`;
  return (
    <Pressable testID="food-cart-bar" accessibilityRole="button" accessibilityLabel={`View food cart, ${text}, ${cart.outlet.name}`} onPress={() => router.push(foodCartRoute)} style={({ pressed }) => [styles.bar, expired && styles.expired, pressed && styles.pressed]}>
      <LineIcon name="bowl" size={22} color={colors.white} />
      <View style={styles.texts}>
        <Text style={styles.title} numberOfLines={1}>{text}</Text>
        <Text style={styles.outlet} numberOfLines={1}>{cart.outlet.name}</Text>
      </View>
      <Text style={styles.title}>Food Cart</Text>
      <LineIcon name="chevron-right" size={18} color={colors.white} />
    </Pressable>
  );
}

const styles = StyleSheet.create({
  bar: { minHeight: 56, flexDirection: "row", alignItems: "center", gap: 12, paddingHorizontal: spacing.md, paddingVertical: spacing.sm, backgroundColor: colors.primary },
  expired: { backgroundColor: colors.textMuted },
  pressed: { opacity: 0.85 },
  texts: { flex: 1, minWidth: 0 },
  title: { ...typography.buttonSmall, color: colors.white },
  outlet: { ...typography.small, color: colors.white },
});
