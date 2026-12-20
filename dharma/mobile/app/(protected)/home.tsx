import React, { useState } from "react";
import { Alert, Keyboard, KeyboardAvoidingView, Platform, Pressable, RefreshControl, ScrollView, StyleSheet, Text, useWindowDimensions, View } from "react-native";
import { Redirect, router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";
import { useQuery } from "@tanstack/react-query";

import { getAddresses } from "../../src/api/addresses";
import { useAuthStore } from "../../src/auth/store";
import { borderRadius, colors, DharmaSearchBar, EmptyState, ErrorState, LineIcon, Skeleton, spacing } from "../../src/design-system";
import { useCartQuantities } from "../../src/features/cart/useCartQuantities";
import { CategoryCard } from "../../src/features/marketplace/CategoryCard";
import { categoryImage, findCategories, selectDailyEssentials, selectFestivalProducts } from "../../src/features/marketplace/homeSections";
import { MarketplaceHeader } from "../../src/features/marketplace/MarketplaceHeader";
import { MarketplaceTabBar } from "../../src/features/marketplace/MarketplaceTabBar";
import { ProductCard } from "../../src/features/marketplace/ProductCard";
import { ProductCarousel } from "../../src/features/marketplace/ProductCarousel";
import { PromotionalBanner } from "../../src/features/marketplace/PromotionalBanner";
import { SectionHeader } from "../../src/features/marketplace/SectionHeader";
import { productListRoute, useCatalogue } from "../../src/features/marketplace/useCatalogue";
import { selectPreferredAddress } from "../../src/features/orders/orderReview";
import { useOrderReviewStore } from "../../src/features/orders/orderReviewStore";
import { PendingOrderNotice } from "../../src/features/orders/PendingOrderNotice";

const CAROUSEL_LIMIT = 10;
const GRID_GAP = 12;

function showNotifications() {
  const message = "Notifications are not available yet. You can follow your orders under Orders.";
  // Alert does nothing on the web.
  if (Platform.OS === "web") globalThis.alert(message);
  else Alert.alert("Notifications", message);
}

export default function HomeScreen() {
  const { width } = useWindowDimensions();
  const status = useAuthStore((state) => state.status);
  const user = useAuthStore((state) => state.user);
  const selectedAddressId = useOrderReviewStore((state) => state.selectedAddressId);
  const [search, setSearch] = useState("");
  const [refreshing, setRefreshing] = useState(false);

  const { categories, products } = useCatalogue();
  const addresses = useQuery({ queryKey: ["addresses"], queryFn: getAddresses, enabled: status === "authenticated" });
  const cart = useCartQuantities();

  if (status === "unauthenticated") return <Redirect href="/(public)/login" />;

  const allProducts = products.data?.items ?? [];
  const daily = selectDailyEssentials(allProducts);
  const festival = selectFestivalProducts(allProducts);
  const address = selectPreferredAddress(addresses.data ?? [], selectedAddressId);
  const location = address ? `${address.city}, ${address.state}` : addresses.data ? "Add address" : "Delivery address";
  const columns = Math.max(2, Math.floor((width - spacing.md * 2 + GRID_GAP) / (180 + GRID_GAP)));
  const cellWidth = Math.floor((width - spacing.md * 2 - GRID_GAP * (columns - 1)) / columns);

  const openProducts = (params?: { categoryId?: string; search?: string }) => {
    Keyboard.dismiss();
    router.push(productListRoute(params));
  };
  const submitSearch = () => {
    const text = search.trim();
    if (text) openProducts({ search: text });
  };
  const refresh = async () => {
    setRefreshing(true);
    await Promise.all([categories.refetch(), products.refetch(), cart.cart.refetch(), addresses.refetch()]);
    setRefreshing(false);
  };

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right"]}>
      <KeyboardAvoidingView style={styles.fill} behavior={Platform.OS === "ios" ? "padding" : undefined}>
        <ScrollView
          testID="home-scroll"
          style={styles.fill}
          contentContainerStyle={styles.content}
          showsVerticalScrollIndicator={false}
          keyboardShouldPersistTaps="handled"
          keyboardDismissMode="on-drag"
          refreshControl={<RefreshControl refreshing={refreshing} onRefresh={() => void refresh()} colors={[colors.primary]} tintColor={colors.primary} />}
        >
          <MarketplaceHeader
            displayName={user?.displayName}
            location={location}
            // The address of an order that may exist must not change.
            locationDisabled={cart.locked}
            onLocationPress={() => router.push("/(protected)/address-select")}
            onNotificationPress={showNotifications}
          />
          <DharmaSearchBar value={search} onChangeText={setSearch} onSubmit={submitSearch} placeholder="Search pooja samagri, products and essentials..." style={styles.search} />
          {search.trim() ? (
            <View style={styles.suggestions} testID="search-suggestions">
              <Suggestion label={`Search for “${search.trim()}”`} icon="search" onPress={submitSearch} />
              {findCategories(categories.data ?? [], search).map((category) => (
                <Suggestion key={category.id} label={`${category.name} in Categories`} icon="grid" onPress={() => openProducts({ categoryId: category.id })} />
              ))}
            </View>
          ) : null}

          <View style={styles.notice}>
            <PendingOrderNotice />
          </View>
          <PromotionalBanner onPress={() => openProducts()} />

          <View style={styles.section}>
            <SectionHeader title="Shop by Category" onViewAll={() => router.navigate("/(protected)/categories")} />
            {categories.isPending ? (
              <LoadingRow testID="categories-loading" width={92} height={92} />
            ) : !categories.data ? (
              <ErrorState testID="categories-error" title="Categories could not be loaded" message="Please check your connection." onRetry={() => void categories.refetch()} style={styles.state} />
            ) : categories.data.length === 0 ? (
              <EmptyState testID="categories-empty" title="No categories yet" message="Please come back later." style={styles.state} />
            ) : (
              <ScrollView horizontal showsHorizontalScrollIndicator={false} keyboardShouldPersistTaps="handled" contentContainerStyle={styles.categories}>
                {categories.data.map((category) => (
                  <CategoryCard key={category.id} category={category} imageReference={categoryImage(category.id, allProducts)} onPress={() => openProducts({ categoryId: category.id })} />
                ))}
              </ScrollView>
            )}
          </View>

          {products.isPending ? (
            <View style={styles.section}>
              <SectionHeader title="Explore Products" />
              <LoadingRow testID="products-loading" width={164} height={240} />
            </View>
          ) : !products.data ? (
            <ErrorState testID="products-error" title="Products could not be loaded" message="Please check your connection." onRetry={() => void products.refetch()} style={styles.section} />
          ) : allProducts.length === 0 ? (
            <EmptyState testID="products-empty" title="No products yet" message="New pooja essentials will appear here." icon={<LineIcon name="diya" color={colors.primary} />} style={styles.section} />
          ) : (
            <>
              <View style={styles.section}>
                <SectionHeader title="Explore Products" onViewAll={() => openProducts()} />
                <ProductCarousel testID="products-carousel" products={allProducts.slice(0, CAROUSEL_LIMIT)} actions={cart} />
              </View>
              {daily.length > 0 ? (
                <View style={styles.section} testID="daily-section">
                  <SectionHeader title="Daily Pooja Essentials" />
                  <View style={styles.grid}>
                    {daily.map((product) => (
                      <ProductCard key={product.id} product={product} quantity={cart.quantityOf(product.id)} disabled={cart.disabled} onChangeQuantity={(change) => cart.changeQuantity(product.id, change)} style={{ width: cellWidth }} />
                    ))}
                  </View>
                </View>
              ) : null}
              {festival.length > 0 ? (
                <View style={[styles.section, styles.festival]} testID="festival-section">
                  <SectionHeader title="Festival Collections" />
                  <ProductCarousel products={festival} actions={cart} />
                </View>
              ) : null}
            </>
          )}
        </ScrollView>
        {cart.errorMessage ? <Text style={styles.cartError} accessibilityRole="alert">{cart.errorMessage}</Text> : null}
      </KeyboardAvoidingView>
      <MarketplaceTabBar activeTab="home" />
    </SafeAreaView>
  );
}

function Suggestion({ label, icon, onPress }: { label: string; icon: "search" | "grid"; onPress: () => void }) {
  return (
    <Pressable accessibilityRole="button" accessibilityLabel={label} onPress={onPress} style={styles.suggestion}>
      <LineIcon name={icon} size={18} color={colors.textMuted} />
      <Text style={styles.suggestionText} numberOfLines={1}>{label}</Text>
      <LineIcon name="chevron-right" size={16} color={colors.textMuted} />
    </Pressable>
  );
}

function LoadingRow({ width, height, testID }: { width: number; height: number; testID: string }) {
  return (
    <View testID={testID} style={styles.loadingRow}>
      {[0, 1, 2, 3].map((index) => <Skeleton key={index} width={width} height={height} radius={borderRadius.lg} />)}
    </View>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  fill: { flex: 1 },
  content: { flexGrow: 1, paddingBottom: spacing.lg },
  search: { marginBottom: spacing.md },
  suggestions: { marginHorizontal: spacing.md, marginTop: -spacing.sm, marginBottom: spacing.md, borderWidth: 1, borderColor: colors.border, borderRadius: borderRadius.md, overflow: "hidden" },
  suggestion: { minHeight: 46, flexDirection: "row", alignItems: "center", gap: 10, paddingHorizontal: 14, backgroundColor: colors.white },
  suggestionText: { flex: 1, fontFamily: "Inter", fontSize: 14, color: colors.text },
  notice: { paddingHorizontal: spacing.md },
  section: { marginTop: spacing.lg },
  state: { paddingVertical: spacing.sm },
  categories: { gap: 12, paddingHorizontal: spacing.md },
  grid: { flexDirection: "row", flexWrap: "wrap", gap: GRID_GAP, paddingHorizontal: spacing.md },
  festival: { paddingVertical: spacing.md, backgroundColor: colors.primaryLight },
  loadingRow: { flexDirection: "row", gap: 12, paddingHorizontal: spacing.md, overflow: "hidden" },
  cartError: { fontFamily: "Inter", fontSize: 14, color: colors.errorText, backgroundColor: colors.errorLight, textAlign: "center", padding: 12 },
});
