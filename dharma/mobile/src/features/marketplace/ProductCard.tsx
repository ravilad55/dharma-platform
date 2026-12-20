import React from "react";
import { Pressable, type StyleProp, StyleSheet, Text, View, type ViewStyle } from "react-native";
import { router } from "expo-router";

import type { Product } from "../../api/catalog";
import { borderRadius, colors, shadows, spacing } from "../../design-system";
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
        <View style={styles.text}>
          <Text style={styles.name} numberOfLines={2}>{product.name}</Text>
          <Text style={styles.price}>{formatPrice(product.price, product.currency)}</Text>
        </View>
      </Pressable>
      <View style={styles.control}>
        <QuantityControl product={product} quantity={quantity} disabled={disabled} onChangeQuantity={onChangeQuantity} />
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  card: { width: 164, borderRadius: borderRadius.lg, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.white, ...shadows.sm },
  image: { width: "100%", aspectRatio: 1, borderTopLeftRadius: borderRadius.lg - 1, borderTopRightRadius: borderRadius.lg - 1, overflow: "hidden", backgroundColor: colors.warmCreamLight },
  open: { flexGrow: 1 },
  pressed: { opacity: 0.85 },
  text: { flexGrow: 1, paddingHorizontal: 12, paddingTop: 12 },
  control: { paddingHorizontal: 12, paddingBottom: 12 },
  name: { flexGrow: 1, fontFamily: "Inter", fontSize: 14, lineHeight: 19, minHeight: 38, fontWeight: "600", color: colors.text },
  price: { fontFamily: "Inter", fontSize: 17, fontWeight: "800", color: colors.text, marginTop: spacing.xs, marginBottom: 10 },
});
