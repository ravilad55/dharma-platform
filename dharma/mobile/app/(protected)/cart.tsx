import React, { useState } from "react";
import { ActivityIndicator, FlatList, Pressable, StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";
import { useQuery } from "@tanstack/react-query";

import { type Cart, getCart } from "../../src/api/cart";
import { borderRadius, colors, ConfirmDialog, DharmaButton, ErrorState, LineIcon, Notice, Skeleton, spacing, typography } from "../../src/design-system";
import { CartItemCard } from "../../src/features/cart/CartItemCard";
import { EmptyCart } from "../../src/features/cart/EmptyCart";
import { needsPriceAcceptance } from "../../src/features/cart/PriceChangeNotice";
import { PriceSummary } from "../../src/features/cart/PriceSummary";
import { TotalBar } from "../../src/features/cart/TotalBar";
import { useCartChanges } from "../../src/features/cart/useCartChanges";
import { MarketplaceTabBar } from "../../src/features/marketplace/MarketplaceTabBar";
import { TabHeader } from "../../src/features/marketplace/TabHeader";
import { useCheckout } from "../../src/features/orders/checkoutStore";
import { getShortageText } from "../../src/features/orders/orderReview";
import { PendingOrderNotice } from "../../src/features/orders/PendingOrderNotice";

const openShop = () => router.replace("/(protected)/samagri");

export default function CartScreen() {
  const cart = useQuery({ queryKey: ["cart"], queryFn: getCart });
  const count = cart.data?.itemCount ?? 0;

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right"]}>
      <TabHeader title="My Cart" subtitle={count > 0 ? `${count} ${count === 1 ? "item" : "items"}` : undefined} />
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
  const [asking, setAsking] = useState(false);
  const { currency } = cart;
  const unavailable = cart.items.some((item) => !item.available);
  const blocked = unavailable ? "Remove unavailable items" : cart.hasPriceChanges ? "Accept the new prices first" : null;
  // A refused price is explained at its product, as long as that is still waiting for an answer.
  const error = changes.error && !cart.items.some((item) => item.id === changes.error?.priceOfItemId && needsPriceAcceptance(item)) ? changes.error.message : null;

  const messages = (
    <>
      {outdated ? (
        <Notice tone="warning" testID="cart-outdated" message="Your cart could not be updated. It may have changed.">
          <Pressable accessibilityRole="button" accessibilityLabel="Try Again" onPress={onReload} style={styles.textButton}><Text style={styles.link}>Try Again</Text></Pressable>
        </Notice>
      ) : null}
      {error ? <Notice tone="error" message={error} /> : null}
    </>
  );

  if (cart.items.length === 0) return <><View style={styles.notice}>{messages}</View><EmptyCart onShop={openShop} /></>;
  return (
    <>
      <FlatList
        data={cart.items}
        keyExtractor={(item) => item.id}
        ItemSeparatorComponent={Divider}
        renderItem={({ item }) => <CartItemCard item={item} currency={currency} shortage={getShortageText(shortages, item.productId, item.quantity)} changes={changes} />}
        contentContainerStyle={styles.list}
        showsVerticalScrollIndicator={false}
        ListHeaderComponent={
          <View style={styles.shopRow}>
            <View style={styles.shop}>
              <LineIcon name="shop" size={22} color={colors.primary} />
              <View style={styles.shopText}>
                <Text style={styles.shopCaption}>Sold by</Text>
                <Text style={styles.shopName} numberOfLines={2}>{cart.shopName ?? "Pooja Samagri Shop"}</Text>
              </View>
            </View>
            {changes.pending ? (
              <ActivityIndicator size="small" color={colors.primary} accessibilityLabel="Updating your cart" style={styles.textButton} />
            ) : (
              <Pressable accessibilityRole="button" accessibilityLabel="Clear cart" accessibilityState={{ disabled: changes.disabled }} disabled={changes.disabled} onPress={() => setAsking(true)} style={styles.textButton}>
                <Text style={[styles.link, changes.disabled && styles.dimmed]}>Clear cart</Text>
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
            />
            <DharmaButton title="Continue Shopping" variant="text" size="medium" onPress={openShop} />
          </View>
        }
      />
      <TotalBar
        // While new prices wait for an answer there are two totals; both are in the summary.
        total={cart.hasPriceChanges ? null : cart.total}
        currency={currency}
        messages={<>{messages}{blocked ? <Text style={styles.blocked} accessibilityRole="alert">{blocked}</Text> : null}</>}
      >
        <DharmaButton title="Proceed to Checkout" disabled={blocked !== null || changes.pending} onPress={() => router.push("/(protected)/order-review")} />
      </TotalBar>
      <ConfirmDialog
        visible={asking && !changes.disabled}
        title="Clear your cart?"
        message="All products will be removed from your cart."
        confirmLabel="Yes, Clear Cart"
        cancelLabel="Keep Products"
        confirmTestID="clear-confirm"
        cancelTestID="clear-keep"
        onConfirm={() => { setAsking(false); changes.clear(); }}
        onCancel={() => setAsking(false)}
      />
    </>
  );
}

const Divider = () => <View style={styles.divider} />;

function CartSkeleton() {
  return (
    <View testID="cart-loading" accessibilityLabel="Loading your cart" style={styles.list}>
      {[0, 1, 2].map((index) => (
        <View key={index} style={styles.skeletonCard}>
          <Skeleton width={80} height={80} radius={borderRadius.md} accessibilityLabel="Loading product image" />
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
  list: { paddingHorizontal: spacing.md, paddingBottom: spacing.md },
  divider: { height: 1, backgroundColor: colors.border },
  shopRow: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: spacing.sm, paddingLeft: 12, paddingRight: spacing.sm, paddingVertical: spacing.sm, borderRadius: borderRadius.md, backgroundColor: colors.primaryLight },
  shop: { flexShrink: 1, flexDirection: "row", alignItems: "center", gap: 10 },
  shopText: { flexShrink: 1 },
  shopCaption: { ...typography.caption, color: colors.textOnSoft },
  shopName: { ...typography.bodyStrong, color: colors.text },
  textButton: { minWidth: 44, minHeight: 44, alignItems: "flex-end", justifyContent: "center" },
  link: { ...typography.buttonSmall, color: colors.primary },
  dimmed: { opacity: 0.4 },
  footer: { gap: spacing.sm, marginTop: spacing.sm },
  blocked: { ...typography.label, color: colors.saffronText, textAlign: "center" },
  skeletonCard: { flexDirection: "row", paddingVertical: spacing.md, gap: 12, borderBottomWidth: 1, borderBottomColor: colors.border },
  skeletonText: { flex: 1, gap: spacing.sm },
});
