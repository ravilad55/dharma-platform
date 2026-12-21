import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";

import type { Product } from "../../api/catalog";
import { borderRadius, colors, Stepper, typography } from "../../design-system";

/** "Add", or the quantity in the cart with minus and plus. A product that cannot be bought says so. */
export function QuantityControl({ product, quantity, disabled, onChangeQuantity }: { product: Product; quantity: number; disabled: boolean; onChangeQuantity: (change: number) => void }) {
  if (quantity > 0) {
    return (
      <Stepper
        compact
        quantity={quantity}
        quantityLabel={`${quantity} in cart`}
        lessLabel={`Remove one ${product.name}`}
        lessDisabled={disabled}
        onLess={() => onChangeQuantity(-1)}
        moreLabel={`Add one ${product.name}`}
        moreDisabled={disabled || !product.isAvailable}
        onMore={() => onChangeQuantity(1)}
      />
    );
  }
  if (!product.isAvailable) {
    return (
      <View style={styles.unavailable}>
        <Text style={styles.unavailableText}>Out of stock</Text>
      </View>
    );
  }
  return (
    <Pressable accessibilityRole="button" accessibilityLabel={`Add ${product.name} to cart`} accessibilityState={{ disabled }} disabled={disabled} onPress={() => onChangeQuantity(1)} style={({ pressed }) => [styles.add, pressed && styles.pressed, disabled && styles.dimmed]}>
      <Text style={styles.addText}>Add</Text>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  add: { minWidth: 84, minHeight: 44, alignItems: "center", justifyContent: "center", paddingHorizontal: 12, borderRadius: borderRadius.md, borderWidth: 1, borderColor: colors.primary, backgroundColor: colors.white },
  addText: { ...typography.buttonSmall, color: colors.primary },
  pressed: { backgroundColor: colors.primaryLight },
  dimmed: { opacity: 0.5 },
  unavailable: { minHeight: 44, justifyContent: "center" },
  unavailableText: { ...typography.label, color: colors.errorText },
});
