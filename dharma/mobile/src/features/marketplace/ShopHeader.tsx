import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";

import { colors, LineIcon } from "../../design-system";

/** Back, title and the cart with its number of units: the header of the product list and of a product. */
export function ShopHeader({ title, itemCount, onBack }: { title: string; itemCount: number; onBack: () => void }) {
  return (
    <View style={styles.header}>
      <Pressable accessibilityRole="button" accessibilityLabel="Go back" onPress={onBack} style={styles.button}><Text style={styles.back}>‹</Text></Pressable>
      <Text style={styles.title} accessibilityRole="header" numberOfLines={1}>{title}</Text>
      <Pressable accessibilityRole="button" accessibilityLabel={`Cart, ${itemCount} items`} onPress={() => router.push("/(protected)/cart")} style={[styles.button, styles.cart]}>
        <LineIcon name="cart" size={26} color={colors.text} />
        {itemCount > 0 ? <View style={styles.badge}><Text style={styles.badgeText} maxFontSizeMultiplier={1}>{itemCount > 99 ? "99+" : itemCount}</Text></View> : null}
      </Pressable>
    </View>
  );
}

const styles = StyleSheet.create({
  header: { minHeight: 60, flexDirection: "row", alignItems: "center", justifyContent: "space-between" },
  button: { width: 44, minHeight: 44, justifyContent: "center" },
  back: { color: colors.text, fontSize: 40, fontWeight: "300", lineHeight: 42 },
  title: { flexShrink: 1, fontFamily: "Inter", color: colors.text, fontSize: 20, fontWeight: "800" },
  cart: { alignItems: "center" },
  badge: { position: "absolute", top: 2, right: 0, minWidth: 20, height: 20, paddingHorizontal: 4, borderRadius: 10, borderWidth: 1.5, borderColor: colors.white, backgroundColor: colors.primary, alignItems: "center", justifyContent: "center" },
  badgeText: { fontFamily: "Inter", color: colors.white, fontSize: 11, lineHeight: 14, fontWeight: "800" },
});
