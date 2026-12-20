import React, { useState } from "react";
import { ActivityIndicator, FlatList, Pressable, ScrollView, StyleSheet, Text, View } from "react-native";
import { router, useLocalSearchParams } from "expo-router";
import { SafeAreaView, useSafeAreaInsets } from "react-native-safe-area-context";
import { useQuery } from "@tanstack/react-query";

import { getCategories, Product } from "../../src/api/catalog";
import { borderRadius, colors, DharmaSearchBar, ErrorState, LineIcon, shadows, spacing } from "../../src/design-system";
import { useCartQuantities } from "../../src/features/cart/useCartQuantities";
import { QuantityControl } from "../../src/features/marketplace/QuantityControl";
import { ShopHeader } from "../../src/features/marketplace/ShopHeader";
import { productRoute } from "../../src/features/marketplace/useCatalogue";
import { useProductList } from "../../src/features/marketplace/useProductList";
import { PendingOrderNotice } from "../../src/features/orders/PendingOrderNotice";
import { ProductImage } from "../../src/features/samagri/ProductImage";
import { formatPrice } from "../../src/utils/money";

function ProductRow({ product, quantity, disabled, onChangeQuantity }: { product: Product; quantity: number; disabled: boolean; onChangeQuantity: (change: number) => void }) {
  const open = () => router.push(productRoute(product.id));
  return (
    <View style={styles.card} testID={`product-${product.id}`}>
      {/* Hidden from screen readers: the text next to it is the same button. */}
      <Pressable testID={`open-image-${product.id}`} onPress={open} accessible={false} tabIndex={-1} aria-hidden importantForAccessibility="no-hide-descendants" style={styles.imageFrame}>
        <ProductImage imageReference={product.imageUrl} />
      </Pressable>
      <View style={styles.productInfo}>
        <Pressable testID={`open-product-${product.id}`} accessibilityRole="button" accessibilityLabel={`${product.name}, ${formatPrice(product.price, product.currency)}, view details`} onPress={open} style={({ pressed }) => [styles.open, pressed && styles.pressed]}>
          <Text style={styles.name} numberOfLines={2}>{product.name}</Text>
          {product.shortDescription ? <Text style={styles.description} numberOfLines={2}>{product.shortDescription}</Text> : null}
        </Pressable>
        <View style={styles.productBottomRow}>
          <Text style={styles.price}>{formatPrice(product.price, product.currency)}</Text>
          <View style={styles.control}>
            <QuantityControl product={product} quantity={quantity} disabled={disabled} onChangeQuantity={onChangeQuantity} />
          </View>
        </View>
      </View>
    </View>
  );
}

export default function SamagriScreen() {
  const insets = useSafeAreaInsets();
  // Home and Categories open the list with a category or a search; afterwards the customer changes both here.
  const params = useLocalSearchParams<{ categoryId?: string; search?: string }>();
  const [search, setSearch] = useState(params.search ?? "");
  const [categoryId, setCategoryId] = useState<string | undefined>(params.categoryId);
  const categories = useQuery({ queryKey: ["product-categories"], queryFn: getCategories });
  const { query, products, totalCount } = useProductList({ categoryId, search });
  const { cart, disabled, errorMessage, quantityOf, changeQuantity } = useCartQuantities();
  const itemCount = cart.data?.itemCount ?? 0;
  const searching = search.trim().length > 0;
  const filtered = searching || categoryId !== undefined;
  const selectedCategory = categories.data?.find((category) => category.id === categoryId);
  const listTitle = searching ? "Search Results" : selectedCategory?.name ?? (categoryId ? "Products" : "All Products");

  const showAll = () => {
    setSearch("");
    setCategoryId(undefined);
  };
  const loadMore = () => {
    if (query.hasNextPage && !query.isFetching && !query.isFetchNextPageError) void query.fetchNextPage();
  };

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right"]}>
      <View style={styles.screenContainer}>
        <ShopHeader title="Pooja Samagri" itemCount={itemCount} onBack={() => router.back()} />
        <PendingOrderNotice />
        <DharmaSearchBar value={search} onChangeText={setSearch} placeholder="Search items..." style={styles.search} />
        <ScrollView horizontal showsHorizontalScrollIndicator={false} contentContainerStyle={styles.chips} style={styles.categoryScroll} keyboardShouldPersistTaps="handled">
          {(categories.data ?? []).map((category) => {
            const selected = category.id === categoryId;
            return (
              <Pressable key={category.id} accessibilityRole="button" accessibilityState={{ selected }} accessibilityLabel={`${category.name} category`} onPress={() => setCategoryId(selected ? undefined : category.id)} style={[styles.chip, selected && styles.chipActive]}>
                <Text style={[styles.chipText, selected && styles.chipTextActive]}>{category.name}</Text>
              </Pressable>
            );
          })}
        </ScrollView>
        <View style={styles.sectionHeader}>
          <View style={styles.sectionText}>
            <Text style={styles.sectionTitle} accessibilityRole="header" numberOfLines={1}>{listTitle}</Text>
            {query.data ? <Text style={styles.count}>{totalCount} {totalCount === 1 ? "product" : "products"}</Text> : null}
          </View>
          {filtered ? (
            <Pressable accessibilityRole="button" accessibilityLabel="View all products" onPress={showAll} style={styles.viewAll}>
              <Text style={styles.viewAllText}>View All</Text>
              <LineIcon name="chevron-right" size={16} color={colors.primary} />
            </Pressable>
          ) : null}
        </View>
        {query.isPending ? (
          <View style={styles.state}><ActivityIndicator color={colors.primary} accessibilityLabel="Loading products" /></View>
        ) : !query.data ? (
          <ErrorState testID="products-error" title="Products could not be loaded" message="Please check your connection." onRetry={() => void query.refetch()} style={styles.state} />
        ) : (
          <FlatList
            testID="product-list"
            style={styles.products}
            data={products}
            keyExtractor={(product) => product.id}
            renderItem={({ item }) => <ProductRow product={item} quantity={quantityOf(item.id)} disabled={disabled} onChangeQuantity={(change) => changeQuantity(item.id, change)} />}
            contentContainerStyle={styles.list}
            showsVerticalScrollIndicator={false}
            keyboardShouldPersistTaps="handled"
            onEndReached={loadMore}
            onEndReachedThreshold={0.5}
            ListEmptyComponent={<View style={styles.state}><Text style={styles.stateText}>{searching ? "No products match your search." : "There are no products here yet."}</Text></View>}
            ListFooterComponent={
              query.isFetchingNextPage ? (
                <ActivityIndicator color={colors.primary} style={styles.footer} accessibilityLabel="Loading more products" />
              ) : query.isFetchNextPageError ? (
                <Pressable accessibilityRole="button" accessibilityLabel="Load more products again" onPress={() => void query.fetchNextPage()} style={styles.more}><Text style={styles.viewAllText}>More products could not be loaded. Try again</Text></Pressable>
              ) : null
            }
          />
        )}
        {errorMessage ? <Text style={styles.cartError} accessibilityRole="alert">{errorMessage}</Text> : null}
        {itemCount > 0 ? (
          <View style={[styles.cartBar, { marginBottom: Math.max(insets.bottom, spacing.sm) }]}>
            <LineIcon name="cart" size={24} color={colors.white} />
            <Text style={styles.cartSummary}>{itemCount} {itemCount === 1 ? "Item" : "Items"}  •  {formatPrice(cart.data?.total ?? 0, cart.data?.currency)}</Text>
            <Pressable accessibilityRole="button" accessibilityLabel="View cart" onPress={() => router.push("/(protected)/cart")} style={styles.viewCart}><Text style={styles.viewCartText}>View Cart</Text></Pressable>
          </View>
        ) : null}
      </View>
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  screenContainer: { flex: 1, paddingHorizontal: spacing.md },
  search: { marginHorizontal: 0, marginBottom: 0 },
  // Without flexShrink: 0 a long product list squeezes the chips.
  categoryScroll: { flexGrow: 0, flexShrink: 0 },
  chips: { gap: spacing.sm, paddingVertical: 12 },
  chip: { minHeight: 44, alignItems: "center", justifyContent: "center", borderWidth: 1, borderColor: colors.border, borderRadius: borderRadius.full, paddingHorizontal: spacing.md, backgroundColor: colors.warmCreamLight },
  chipActive: { backgroundColor: colors.primary, borderColor: colors.primary },
  chipText: { fontFamily: "Inter", color: colors.text, fontSize: 14, fontWeight: "600" },
  chipTextActive: { color: colors.white },
  sectionHeader: { minHeight: 48, flexDirection: "row", alignItems: "center", justifyContent: "space-between", paddingBottom: spacing.sm },
  sectionText: { flexShrink: 1 },
  sectionTitle: { fontFamily: "Inter", fontSize: 18, fontWeight: "700", color: colors.text },
  count: { fontFamily: "Inter", fontSize: 13, color: colors.textMuted, marginTop: 2 },
  viewAll: { minHeight: 44, paddingLeft: spacing.sm, flexDirection: "row", alignItems: "center" },
  viewAllText: { fontFamily: "Inter", color: colors.primary, fontSize: 13, fontWeight: "700" },
  products: { flex: 1 },
  list: { flexGrow: 1, gap: 12, paddingBottom: spacing.lg },
  card: { flexDirection: "row", padding: 12, borderRadius: borderRadius.lg, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.white, ...shadows.sm },
  imageFrame: { width: 112, height: 112, borderRadius: borderRadius.md, overflow: "hidden", backgroundColor: colors.warmCreamLight },
  productInfo: { flex: 1, minWidth: 0, paddingLeft: 12 },
  open: { minHeight: 44 },
  pressed: { opacity: 0.7 },
  name: { fontFamily: "Inter", color: colors.text, fontSize: 16, lineHeight: 21, fontWeight: "700" },
  description: { fontFamily: "Inter", color: colors.textMuted, fontSize: 13, lineHeight: 18, marginTop: spacing.xs },
  productBottomRow: { flexGrow: 1, flexDirection: "row", flexWrap: "wrap", alignItems: "center", alignContent: "flex-end", justifyContent: "space-between", gap: spacing.sm, marginTop: spacing.sm },
  price: { fontFamily: "Inter", color: colors.text, fontSize: 18, fontWeight: "800" },
  control: { minWidth: 124 },
  state: { flex: 1, alignItems: "center", justifyContent: "center", padding: spacing.xl },
  stateText: { fontFamily: "Inter", fontSize: 14, color: colors.textMuted, textAlign: "center" },
  footer: { paddingVertical: spacing.md },
  more: { minHeight: 44, alignItems: "center", justifyContent: "center" },
  cartBar: { minHeight: 68, gap: spacing.sm, borderRadius: borderRadius.lg, backgroundColor: colors.primary, flexDirection: "row", alignItems: "center", paddingHorizontal: spacing.md, marginTop: spacing.sm, ...shadows.lg },
  cartSummary: { flex: 1, fontFamily: "Inter", color: colors.white, fontSize: 16, fontWeight: "700" },
  viewCart: { minHeight: 44, justifyContent: "center", borderWidth: 1.5, borderColor: colors.white, borderRadius: borderRadius.full, paddingHorizontal: spacing.md },
  viewCartText: { fontFamily: "Inter", color: colors.white, fontSize: 14, fontWeight: "700" },
  cartError: { fontFamily: "Inter", fontSize: 14, color: colors.errorText, backgroundColor: colors.errorLight, textAlign: "center", padding: 12, borderRadius: borderRadius.md },
});
