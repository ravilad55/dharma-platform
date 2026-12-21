import React from "react";
import { Pressable, type StyleProp, StyleSheet, Text, View, type ViewStyle } from "react-native";
import { router } from "expo-router";

import type { Product } from "../../api/catalog";
import { borderRadius, colors, spacing, typography } from "../../design-system";
import { formatPrice } from "../../utils/money";
import { ProductImage } from "../samagri/ProductImage";
import { QuantityControl } from "./QuantityControl";
import { productRoute } from "./useCatalogue";

type ProductCardProps = {
  product: Product;
  quantity: number;
  disabled: boolean;
  onChangeQuantity: (change: number) => void;
  style?: StyleProp<ViewStyle>;
};

/**
 * A product in a carousel or a grid. The catalogue knows no original price and no stock level, so the card shows neither a discount nor
 * "In stock"; it only says if a product cannot be bought.
 */
export function ProductCard({ product, quantity, disabled, onChangeQuantity, style }: ProductCardProps) {
  return (
    <View testID={`product-${product.id}`} style={[styles.card, style]}>
      <Pressable testID={`open-product-${product.id}`} accessibilityRole="button" accessibilityLabel={`${product.name}, ${formatPrice(product.price, product.currency)}, view details`} onPress={() => router.push(productRoute(product.id))} style={({ pressed }) => [styles.open, pressed && styles.pressed]}>
        <View style={styles.image}>
          <ProductImage imageReference={product.imageUrl} />
        </View>
        <Text style={styles.name} numberOfLines={2}>{product.name}</Text>
      </Pressable>
      <View style={styles.row}>
        <Text style={styles.price}>{formatPrice(product.price, product.currency)}</Text>
        <View style={styles.control}>
          <QuantityControl product={product} quantity={quantity} disabled={disabled} onChangeQuantity={onChangeQuantity} />
        </View>
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  card: { width: 164 },
  open: { flexGrow: 1 },
  pressed: { opacity: 0.85 },
  image: { width: "100%", aspectRatio: 1, borderRadius: borderRadius.md, overflow: "hidden", backgroundColor: colors.warmCreamLight },
  name: { ...typography.label, color: colors.text, marginTop: spacing.sm },
  // A long price or a large system font puts the button on its own line.
  row: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", justifyContent: "space-between", columnGap: spacing.xs, marginTop: spacing.xs },
  price: { ...typography.price, color: colors.text },
  control: { marginLeft: "auto" },
});
