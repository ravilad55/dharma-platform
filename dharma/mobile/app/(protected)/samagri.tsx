import React, { useState } from "react";
import { ActivityIndicator, FlatList, Pressable, ScrollView, StyleSheet, Text, View } from "react-native";
import { router, useLocalSearchParams } from "expo-router";
import { SafeAreaView, useSafeAreaInsets } from "react-native-safe-area-context";
import { useQuery } from "@tanstack/react-query";

import { getCategories } from "../../src/api/catalog";
import { borderRadius, Chip, colors, DharmaSearchBar, ErrorState, LineIcon, shadows, spacing, typography } from "../../src/design-system";
import { useCartQuantities } from "../../src/features/cart/useCartQuantities";
import { ProductCard } from "../../src/features/marketplace/ProductCard";
import { GRID_GAP, ProductGridSkeleton, useProductColumns } from "../../src/features/marketplace/ProductGrid";
import { ShopHeader } from "../../src/features/marketplace/ShopHeader";
import { useProductList } from "../../src/features/marketplace/useProductList";
import { PendingOrderNotice } from "../../src/features/orders/PendingOrderNotice";
import { useDebouncedValue } from "../../src/hooks/useDebouncedValue";
import { formatPrice } from "../../src/utils/money";

export default function SamagriScreen() {
  const insets = useSafeAreaInsets();
  // Home and Categories open the list with a category or a search; afterwards the customer changes both here.
  const params = useLocalSearchParams<{ categoryId?: string; search?: string }>();
  const [search, setSearch] = useState(params.search ?? "");
  const [categoryId, setCategoryId] = useState<string | undefined>(params.categoryId);
  const categories = useQuery({ queryKey: ["product-categories"], queryFn: getCategories });
  const settledSearch = useDebouncedValue(search);
  // Emptying the field counts at once.
  const { query, products, totalCount } = useProductList({ categoryId, search: search.trim() ? settledSearch : "" });
  const { columns, cellWidth } = useProductColumns();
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
        <DharmaSearchBar value={search} onChangeText={setSearch} placeholder="Search pooja samagri" style={styles.search} />
        <ScrollView horizontal showsHorizontalScrollIndicator={false} contentContainerStyle={styles.chips} style={styles.categoryScroll} keyboardShouldPersistTaps="handled">
          {categories.data?.length ? <Chip label="All" accessibilityLabel="All categories" selected={categoryId === undefined} onPress={() => setCategoryId(undefined)} /> : null}
          {(categories.data ?? []).map((category) => {
            const selected = category.id === categoryId;
            return <Chip key={category.id} label={category.name} accessibilityLabel={`${category.name} category`} selected={selected} onPress={() => setCategoryId(selected ? undefined : category.id)} />;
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
          <View style={styles.loading}><ProductGridSkeleton testID="products-loading" /></View>
        ) : !query.data ? (
          <ErrorState testID="products-error" title="Products could not be loaded" message="Please check your connection." onRetry={() => void query.refetch()} style={styles.state} />
        ) : (
          <FlatList
            testID="product-list"
            // React Native cannot change the number of columns of an existing list.
            key={columns}
            numColumns={columns}
            columnWrapperStyle={styles.columns}
            style={styles.products}
            data={products}
            keyExtractor={(product) => product.id}
            renderItem={({ item }) => <ProductCard product={item} quantity={quantityOf(item.id)} disabled={disabled} onChangeQuantity={(change) => changeQuantity(item.id, change)} style={{ width: cellWidth }} />}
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
  sectionHeader: { minHeight: 48, flexDirection: "row", alignItems: "center", justifyContent: "space-between", paddingBottom: spacing.sm },
  sectionText: { flexShrink: 1 },
  sectionTitle: { ...typography.heading, color: colors.text },
  count: { ...typography.small, color: colors.textMuted, marginTop: 2 },
  viewAll: { minHeight: 44, paddingLeft: spacing.sm, flexDirection: "row", alignItems: "center" },
  viewAllText: { ...typography.buttonSmall, color: colors.primary },
  products: { flex: 1 },
  list: { flexGrow: 1, gap: spacing.md, paddingBottom: spacing.lg },
  columns: { gap: GRID_GAP },
  // The placeholders bring their own side margin.
  loading: { flex: 1, marginHorizontal: -spacing.md },
  state: { flex: 1, alignItems: "center", justifyContent: "center", padding: spacing.xl },
  stateText: { ...typography.body, color: colors.textMuted, textAlign: "center" },
  footer: { paddingVertical: spacing.md },
  more: { minHeight: 44, alignItems: "center", justifyContent: "center" },
  cartBar: { minHeight: 56, gap: spacing.sm, borderRadius: borderRadius.md, backgroundColor: colors.primary, flexDirection: "row", alignItems: "center", paddingHorizontal: spacing.md, marginTop: spacing.sm, ...shadows.lg },
  cartSummary: { ...typography.bodyStrong, flex: 1, color: colors.white },
  viewCart: { minHeight: 44, justifyContent: "center", paddingLeft: spacing.md },
  viewCartText: { ...typography.buttonSmall, color: colors.white },
  cartError: { ...typography.body, color: colors.errorText, backgroundColor: colors.errorLight, textAlign: "center", padding: 12, borderRadius: borderRadius.md },
});
