import React from "react";
import { FlatList, StyleSheet } from "react-native";

import type { Product } from "../../api/catalog";
import { spacing } from "../../design-system";
import { ProductCard } from "./ProductCard";

type ProductActions = { disabled: boolean; quantityOf: (productId: string) => number; changeQuantity: (productId: string, change: number) => void };

export function ProductCarousel({ products, actions, testID }: { products: Product[]; actions: ProductActions; testID?: string }) {
  return (
    <FlatList
      testID={testID}
      horizontal
      data={products}
      keyExtractor={(product) => product.id}
      renderItem={({ item }) => <ProductCard product={item} quantity={actions.quantityOf(item.id)} disabled={actions.disabled} onChangeQuantity={(change) => actions.changeQuantity(item.id, change)} />}
      extraData={actions}
      showsHorizontalScrollIndicator={false}
      keyboardShouldPersistTaps="handled"
      contentContainerStyle={styles.content}
    />
  );
}

const styles = StyleSheet.create({
  content: { gap: 12, paddingHorizontal: spacing.md, paddingBottom: spacing.xs },
});
