import React from "react";
import { StyleSheet, useWindowDimensions, View } from "react-native";

import type { Product } from "../../api/catalog";
import { borderRadius, Skeleton, spacing } from "../../design-system";
import { ProductCard } from "./ProductCard";

type ProductActions = { disabled: boolean; quantityOf: (productId: string) => number; changeQuantity: (productId: string, change: number) => void };

export const GRID_GAP = 12;

/** Two products side by side on a phone, more on a wide screen. */
export function useProductColumns() {
  const { width } = useWindowDimensions();
  const available = width - spacing.md * 2;
  const columns = Math.max(2, Math.floor((available + GRID_GAP) / (180 + GRID_GAP)));
  return { columns, cellWidth: Math.floor((available - GRID_GAP * (columns - 1)) / columns) };
}

export function ProductGrid({ products, actions, testID }: { products: Product[]; actions: ProductActions; testID?: string }) {
  const { cellWidth } = useProductColumns();
  return (
    <View testID={testID} style={styles.grid}>
      {products.map((product) => (
        <ProductCard key={product.id} product={product} quantity={actions.quantityOf(product.id)} disabled={actions.disabled} onChangeQuantity={(change) => actions.changeQuantity(product.id, change)} style={{ width: cellWidth }} />
      ))}
    </View>
  );
}

export function ProductGridSkeleton({ testID }: { testID: string }) {
  const { columns, cellWidth } = useProductColumns();
  return (
    <View testID={testID} style={styles.grid}>
      {Array.from({ length: columns * 2 }, (_, index) => (
        <View key={index} style={{ width: cellWidth, gap: spacing.sm }}>
          <Skeleton height={cellWidth} radius={borderRadius.md} accessibilityLabel="Loading products" />
          <Skeleton width="80%" height={16} />
          <Skeleton width="40%" height={16} />
        </View>
      ))}
    </View>
  );
}

const styles = StyleSheet.create({
  grid: { flexDirection: "row", flexWrap: "wrap", columnGap: GRID_GAP, rowGap: spacing.md, paddingHorizontal: spacing.md },
});
