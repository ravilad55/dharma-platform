import React from "react";
import { ActivityIndicator, FlatList, Pressable, StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";
import { useQuery } from "@tanstack/react-query";

import { type Cart, getCart } from "../../src/api/cart";
import { borderRadius, colors, DharmaButton, ErrorState, Skeleton, spacing } from "../../src/design-system";
import { CartItemCard } from "../../src/features/cart/CartItemCard";
import { EmptyCart } from "../../src/features/cart/EmptyCart";
import { needsPriceAcceptance } from "../../src/features/cart/PriceChangeNotice";
import { PriceSummary } from "../../src/features/cart/PriceSummary";
import { useCartChanges } from "../../src/features/cart/useCartChanges";
import { MarketplaceTabBar } from "../../src/features/marketplace/MarketplaceTabBar";
import { ScreenHeader } from "../../src/features/marketplace/ScreenHeader";
import { useCheckout } from "../../src/features/orders/checkoutStore";
import { getShortageText } from "../../src/features/orders/orderReview";
import { PendingOrderNotice } from "../../src/features/orders/PendingOrderNotice";
import { formatPrice } from "../../src/utils/money";

const openShop = () => router.replace("/(protected)/samagri");

export default function CartScreen() {
  const cart = useQuery({ queryKey: ["cart"], queryFn: getCart });
  const count = cart.data?.itemCount ?? 0;

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right"]}>
      <ScreenHeader title="My Cart" subtitle={count > 0 ? `${count} ${count === 1 ? "item" : "items"}` : undefined} onBack={() => router.back()} />
      <View style={styles.screen}>
        <View style={styles.notice}><PendingOrderNotice /></View>
        {cart.data ? (
          <CartContent cart={cart.data} outdated={cart.isError} onReload={() => void cart.refetch()} />
        ) : cart.isError ? (
          <View style={styles.centred}>
            <ErrorState testID="cart-error" title="Unable to load your cart" message="Please check your connection. The products in your cart are safe." onRetry={() => void cart.refetch()} />
          </View>
        ) : (
          <CartSkeleton />
        )}
      </View>
      <MarketplaceTabBar activeTab="cart" />
    </SafeAreaView>
  );
}

function CartContent({ cart, outdated, onReload }: { cart: Cart; outdated: boolean; onReload: () => void }) {
  const { shortages } = useCheckout();
  const changes = useCartChanges();
  const { currency } = cart;
  const unavailable = cart.items.some((item) => !item.available);
  const blocked = unavailable ? "Remove unavailable items" : cart.hasPriceChanges ? "Accept the new prices first" : null;
  // A refused price is explained at its product, as long as that is still waiting for an answer.
  const error = changes.error && !cart.items.some((item) => item.id === changes.error?.priceOfItemId && needsPriceAcceptance(item)) ? changes.error.message : null;

  const messages = (
    <>
      {outdated ? (
        <View style={styles.outdated} testID="cart-outdated" accessibilityRole="alert">
          <Text style={styles.outdatedText}>Your cart could not be updated. It may have changed.</Text>
          <Pressable accessibilityRole="button" accessibilityLabel="Try Again" onPress={onReload} style={styles.textButton}><Text style={styles.link}>Try Again</Text></Pressable>
        </View>
      ) : null}
      {error ? <Text style={styles.error} accessibilityRole="alert">{error}</Text> : null}
    </>
  );

  if (cart.items.length === 0) return <>{messages}<EmptyCart onShop={openShop} /></>;
  return (
    <>
      <FlatList
        data={cart.items}
        keyExtractor={(item) => item.id}
        renderItem={({ item }) => <CartItemCard item={item} currency={currency} shortage={getShortageText(shortages, item.productId, item.quantity)} changes={changes} />}
        contentContainerStyle={styles.list}
        showsVerticalScrollIndicator={false}
        ListHeaderComponent={
          <View style={styles.shopRow}>
            <Text style={styles.shopName} numberOfLines={2}>{cart.shopName ?? "Pooja Samagri Shop"}</Text>
            {changes.pending ? (
              <ActivityIndicator size="small" color={colors.primary} accessibilityLabel="Updating your cart" style={styles.textButton} />
            ) : (
              <Pressable accessibilityRole="button" accessibilityLabel="Clear cart" accessibilityState={{ disabled: changes.disabled }} disabled={changes.disabled} onPress={changes.clear} style={styles.textButton}>
                <Text style={styles.link}>Clear</Text>
              </Pressable>
            )}
          </View>
        }
        ListFooterComponent={
          <View style={styles.footer}>
            <PriceSummary
              subtotal={cart.subtotal}
              delivery={cart.deliveryCharge}
              serviceCharge={cart.serviceCharge}
              total={cart.total}
              newTotal={cart.hasPriceChanges ? cart.currentTotal : null}
              currency={currency}
              format={formatPrice}
            />
            <DharmaButton title="Continue Shopping" variant="text" size="medium" onPress={openShop} />
          </View>
        }
      />
      <View style={styles.bottomBar}>
        {messages}
        {blocked ? <Text style={styles.blocked} accessibilityRole="alert">{blocked}</Text> : null}
        <DharmaButton title="Proceed to Checkout" disabled={blocked !== null || changes.pending} onPress={() => router.push("/(protected)/order-review")} />
      </View>
    </>
  );
}

function CartSkeleton() {
  return (
    <View testID="cart-loading" accessibilityLabel="Loading your cart" style={styles.list}>
      {[0, 1, 2].map((index) => (
        <View key={index} style={styles.skeletonCard}>
          <Skeleton width={88} height={88} radius={borderRadius.md} accessibilityLabel="Loading product image" />
          <View style={styles.skeletonText}>
            <Skeleton width="80%" height={16} accessibilityLabel="Loading product name" />
            <Skeleton width="40%" height={14} accessibilityLabel="Loading price" />
            <Skeleton width="60%" height={30} accessibilityLabel="Loading quantity" />
          </View>
        </View>
      ))}
    </View>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  screen: { flex: 1 },
  notice: { paddingHorizontal: spacing.md },
  centred: { flex: 1, justifyContent: "center" },
  list: { gap: 12, paddingHorizontal: spacing.md, paddingBottom: spacing.md },
  shopRow: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: spacing.sm },
  shopName: { flexShrink: 1, fontFamily: "Inter", color: colors.text, fontSize: 17, fontWeight: "800" },
  textButton: { minWidth: 44, minHeight: 44, alignItems: "flex-end", justifyContent: "center" },
  link: { fontFamily: "Inter", color: colors.primary, fontSize: 15, fontWeight: "700" },
  footer: { gap: spacing.sm },
  bottomBar: { gap: spacing.sm, paddingHorizontal: spacing.md, paddingVertical: 12, borderTopWidth: 1, borderTopColor: colors.border, backgroundColor: colors.white },
  blocked: { fontFamily: "Inter", color: colors.saffronText, fontSize: 14, fontWeight: "700", textAlign: "center" },
  error: { fontFamily: "Inter", color: colors.errorText, backgroundColor: colors.errorLight, fontSize: 14, fontWeight: "600", textAlign: "center", padding: 12, borderRadius: borderRadius.md, overflow: "hidden" },
  outdated: { flexDirection: "row", alignItems: "center", gap: spacing.sm, paddingHorizontal: 12, borderRadius: borderRadius.md, backgroundColor: colors.saffronLight },
  outdatedText: { flex: 1, fontFamily: "Inter", color: colors.saffronText, fontSize: 14, paddingVertical: spacing.sm },
  skeletonCard: { flexDirection: "row", padding: 12, gap: 12, borderRadius: borderRadius.lg, borderWidth: 1, borderColor: colors.border },
  skeletonText: { flex: 1, gap: spacing.sm },
});
