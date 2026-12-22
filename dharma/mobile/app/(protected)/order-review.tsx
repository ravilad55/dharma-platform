import React, { useEffect, useRef, useState } from "react";
import { Pressable, ScrollView, StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";
import { useQuery, useQueryClient } from "@tanstack/react-query";

import { getAddresses, CustomerAddress } from "../../src/api/addresses";
import { CartItem, getCart } from "../../src/api/cart";
import { getErrorCode, getErrorStatus } from "../../src/api/errors";
import { useAuthStore } from "../../src/auth/store";
import {
  borderRadius,
  colors,
  DharmaButton,
  ErrorState,
  Notice,
  Skeleton,
  spacing,
  typography,
} from "../../src/design-system";
import { AddressText, AddressTitle } from "../../src/features/addresses/AddressText";
import { EmptyCart } from "../../src/features/cart/EmptyCart";
import { PriceChangeNotice } from "../../src/features/cart/PriceChangeNotice";
import { PriceSummary } from "../../src/features/cart/PriceSummary";
import { TotalBar } from "../../src/features/cart/TotalBar";
import { type CartChanges, useCartChanges } from "../../src/features/cart/useCartChanges";
import { ScreenHeader } from "../../src/features/marketplace/ScreenHeader";
import { useCheckout, type CheckoutResult } from "../../src/features/orders/checkoutStore";
import { getOrderCreateErrorMessage, getShortageText, selectPreferredAddress } from "../../src/features/orders/orderReview";
import { useOrderReviewStore } from "../../src/features/orders/orderReviewStore";
import { formatQuantityLine } from "../../src/features/orders/orderFormat";
import { createdOrderKey } from "../../src/features/orders/createdOrder";
import { PendingOrderNotice } from "../../src/features/orders/PendingOrderNotice";
import { ProductImage } from "../../src/features/samagri/ProductImage";
import { formatPrice } from "../../src/utils/money";

function ReviewItemRow({ item, first, currency, shortage, changes, onAccepted }: { item: CartItem; first: boolean; currency: string; shortage: string | null; changes: CartChanges; onAccepted: () => void }) {
  return (
    <View style={[styles.item, !first && styles.itemBorder]} testID={`review-item-${item.id}`}>
      <View style={styles.itemRow}>
        <View style={styles.itemImage}>
          <ProductImage imageReference={item.imageUrl} />
        </View>
        <View style={styles.itemContent}>
          <Text style={styles.itemName} numberOfLines={2}>
            {item.name}
          </Text>
          <View style={styles.itemAmounts}>
            <Text style={styles.itemQty}>{formatQuantityLine(item.quantity, item.unitPrice, currency)}</Text>
            <Text style={styles.itemTotal}>{formatPrice(item.subtotal, currency)}</Text>
          </View>
          {!item.available || shortage ? <Text style={styles.itemShortage}>{item.available ? shortage : "Currently unavailable"}</Text> : null}
        </View>
      </View>
      <PriceChangeNotice item={item} currency={currency} changes={changes} onAccepted={onAccepted} />
    </View>
  );
}

function AddressCard({ address, onChange }: { address: CustomerAddress; onChange?: () => void }) {
  return (
    <View style={styles.card}>
      <View style={styles.addressHeader}>
        <AddressTitle label={address.label} isDefault={address.isDefault} />
        {onChange ? (
          <Pressable accessibilityRole="button" accessibilityLabel="Change Address" onPress={onChange} style={styles.changeButton}>
            <Text style={styles.changeText}>Change</Text>
          </Pressable>
        ) : null}
      </View>
      <AddressText address={address} />
    </View>
  );
}

export default function OrderReviewScreen() {
  const status = useAuthStore((state) => state.status);
  const queryClient = useQueryClient();
  const selectedAddressId = useOrderReviewStore((state) => state.selectedAddressId);
  const setSelectedAddressId = useOrderReviewStore((state) => state.setSelectedAddressId);

  const cartQuery = useQuery({ queryKey: ["cart"], queryFn: getCart, enabled: status === "authenticated" });
  const addressesQuery = useQuery({ queryKey: ["addresses"], queryFn: getAddresses, enabled: status === "authenticated" });

  // Key, storage and repetition are in the checkout store. This screen only starts a submission and shows its result.
  const checkout = useCheckout();
  const attempt = checkout.attempt;
  const [error, setError] = useState<unknown>(null);
  // From the server's answer until the next screen is there. Nothing can be ordered again in between.
  const [finished, setFinished] = useState(false);
  const changes = useCartChanges();
  const scroll = useRef<ScrollView>(null);
  const unresolved = attempt !== null && !checkout.submitting;

  // The way out of an open order is at the top, and the customer may have scrolled to the total.
  useEffect(() => {
    if (unresolved) scroll.current?.scrollTo({ y: 0, animated: true });
  }, [unresolved]);

  const addresses = addressesQuery.data ?? [];
  // An order whose outcome is open keeps its address, whatever is selected or preferred now.
  const selectedAddress = attempt
    ? (addresses.find((address) => address.id === attempt.addressId) ?? null)
    : selectPreferredAddress(addresses, selectedAddressId);
  const cartData = cartQuery.data;
  const hasInvalidItems = cartData?.items.some((item) => !item.available) ?? false;
  const hasPriceChanges = cartData?.hasPriceChanges ?? false;
  const isEmptyCart = (cartData?.items.length ?? 0) === 0;

  // Repeating an open attempt needs neither cart nor addresses: if the order exists, the cart is already empty.
  const canPlaceOrder =
    !finished &&
    checkout.ready &&
    !checkout.submitting &&
    (attempt !== null ||
      (Boolean(selectedAddress) &&
        !isEmptyCart &&
        !hasInvalidItems &&
        !hasPriceChanges &&
        !changes.pending &&
        !cartQuery.isPending &&
        !cartQuery.isError &&
        !addressesQuery.isPending &&
        !addressesQuery.isError));

  const handlePlaceOrder = async () => {
    if (!canPlaceOrder || !checkout.customerId) return;
    setError(null);
    showResult(await checkout.submit(checkout.customerId, selectedAddress?.id ?? null), "placed");
  };

  const handleGiveUp = async () => {
    if (!checkout.customerId) return;
    setError(null);
    showResult(await checkout.giveUp(checkout.customerId), "givenUp");
  };

  const showResult = (result: CheckoutResult, action: "placed" | "givenUp") => {
    if (result.kind === "ignored") return;
    if (result.kind === "noOrder") {
      void queryClient.invalidateQueries({ queryKey: ["cart"] });
      return;
    }
    if (result.kind === "created") {
      const { order } = result;
      setFinished(true);
      setSelectedAddressId(null);
      // The products are in the order now, so the cart on the device is wrong, even if the new one cannot be loaded.
      void queryClient.resetQueries({ queryKey: ["cart"] });
      void queryClient.invalidateQueries({ queryKey: ["orders"] });
      void queryClient.invalidateQueries({ queryKey: ["order", order.id] });
      if (action === "givenUp") {
        // Cancelled, unless the shop was faster. The order itself says which, and it is no success to announce.
        router.replace(`/(protected)/orders/${order.id}`);
        return;
      }
      queryClient.setQueryData(createdOrderKey(order.id), order);
      router.replace(`/(protected)/orders/confirmation/${order.id}`);
      return;
    }
    const status = getErrorStatus(result.error);
    // The refusal is about the cart or the address as the server has them now.
    if (status === 409) void queryClient.invalidateQueries({ queryKey: ["cart"] });
    if (status === 404 || status === 422) void queryClient.invalidateQueries({ queryKey: ["addresses"] });
    if (getErrorCode(result.error) === "idempotency_conflict") {
      void queryClient.invalidateQueries({ queryKey: ["orders"] });
      router.replace("/(protected)/orders");
      return;
    }
    setError(result.error);
  };

  const renderAddress = () => {
    if (addressesQuery.isPending) {
      return (
        <View style={styles.card} testID="review-address-loading">
          <Skeleton width="40%" height={16} accessibilityLabel="Loading address label" />
          <Skeleton width="70%" height={14} style={styles.skeletonLine} accessibilityLabel="Loading address line" />
          <Skeleton width="55%" height={14} style={styles.skeletonLine} accessibilityLabel="Loading address line" />
          <Skeleton width="45%" height={14} style={styles.skeletonLine} accessibilityLabel="Loading address line" />
        </View>
      );
    }
    if (addressesQuery.isError) {
      return (
        <ErrorState
          testID="review-address-error"
          title="Unable to load your addresses"
          message="Your saved delivery addresses could not be loaded."
          onRetry={() => addressesQuery.refetch()}
        />
      );
    }
    if (!selectedAddress && attempt) {
      return (
        <View style={styles.card} testID="review-pending-address">
          <Text style={styles.addressLine}>Your order keeps the address you chose when you placed it.</Text>
        </View>
      );
    }
    if (!selectedAddress) {
      return (
        <View style={[styles.card, styles.noAddressCard]} testID="review-no-address">
          <Text style={styles.noAddressTitle}>No delivery address</Text>
          <Text style={styles.noAddressText}>Add a delivery address so we know where to send your pooja samagri.</Text>
          <DharmaButton title="Add Address" variant="outline" size="medium" onPress={() => router.push("/(protected)/address-create")} />
        </View>
      );
    }
    return <AddressCard address={selectedAddress} onChange={checkout.locked ? undefined : () => router.push("/(protected)/address-select")} />;
  };

  const renderItems = () => {
    if (cartQuery.isPending) {
      return (
        <View style={styles.card}>
          {[0, 1].map((index) => (
            <View key={index} style={[styles.item, styles.itemRow, index > 0 && styles.itemBorder]}>
              <Skeleton width={56} height={64} radius={borderRadius.md} accessibilityLabel="Loading product image" />
              <View style={styles.itemContent}>
                <Skeleton width="75%" height={16} accessibilityLabel="Loading product name" />
                <Skeleton width="45%" height={13} style={styles.skeletonLine} accessibilityLabel="Loading quantity" />
              </View>
            </View>
          ))}
        </View>
      );
    }
    if (!cartData) return null;
    const rows = cartData.items.map((item, index) => <ReviewItemRow key={item.id} item={item} first={index === 0} currency={cartData.currency} shortage={getShortageText(checkout.shortages, item.productId, item.quantity)} changes={changes} onAccepted={() => setError(null)} />);
    return <View style={styles.card}>{rows}</View>;
  };

  const renderContent = () => {
    // Without a cart to show, the open order is all there is to say.
    if (attempt && (cartQuery.isError || isEmptyCart)) {
      return (
        <ScrollView contentContainerStyle={styles.scrollContent}>
          <PendingOrderNotice onReviewScreen onGiveUp={() => void handleGiveUp()} />
        </ScrollView>
      );
    }
    if (cartQuery.isError) {
      return (
        <ErrorState
          testID="review-cart-error"
          title="Unable to load your cart"
          message="Your cart could not be loaded right now."
          onRetry={() => cartQuery.refetch()}
        />
      );
    }
    if (isEmptyCart && !cartQuery.isPending && !finished) {
      return (
        <EmptyCart testID="review-empty-cart" onShop={() => router.replace("/(protected)/samagri")} />
      );
    }
    return (
      <ScrollView
        ref={scroll}
        contentContainerStyle={styles.scrollContent}
        showsVerticalScrollIndicator={false}
        testID="review-content"
      >
        <PendingOrderNotice onReviewScreen onGiveUp={() => void handleGiveUp()} />
        <Text style={styles.sectionTitle} accessibilityRole="header">Delivery Address</Text>
        {renderAddress()}

        <Text style={styles.sectionTitle} accessibilityRole="header">Order Summary</Text>
        {renderItems()}

        <Text style={styles.sectionTitle} accessibilityRole="header">Price Summary</Text>
        <PriceSummary
          subtotal={cartData?.subtotal ?? 0}
          delivery={cartData?.deliveryCharge ?? 0}
          serviceCharge={cartData?.serviceCharge ?? 0}
          total={cartData?.total ?? 0}
          newTotal={hasPriceChanges ? (cartData?.currentTotal ?? null) : null}
          currency={cartData?.currency ?? "INR"}
        />

        {hasPriceChanges && cartData ? (
          <Notice tone="warning" testID="review-price-changes" message="Prices in your cart have changed. Please accept the new prices before placing the order." style={styles.notice} />
        ) : null}

        {hasInvalidItems ? (
          <View testID="review-invalid-items" style={styles.group}>
            <Notice tone="warning" message="Some items are currently unavailable. Please review your cart before placing the order." style={styles.notice} />
            <DharmaButton title="Review Cart" variant="outline" size="medium" onPress={() => router.dismissTo("/(protected)/cart")} />
          </View>
        ) : null}
      </ScrollView>
    );
  };

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right", "bottom"]}>
      <View style={styles.screen}>
        <ScreenHeader title="Checkout" backLabel="Go back to cart" onBack={() => router.back()} />

        <View style={styles.content}>{renderContent()}</View>

        <TotalBar
          // Only the total of an order that this button would place: not for an open one, and not while prices wait for an answer.
          total={cartData && !isEmptyCart && !cartQuery.isError && !hasPriceChanges && !unresolved ? cartData.total : null}
          currency={cartData?.currency ?? "INR"}
          messages={error ? <Notice tone="error" testID="review-order-error" message={getOrderCreateErrorMessage(error)} /> : null}
        >
          <DharmaButton
            title={attempt ? "Try Again" : "Place Order"}
            testID="place-order"
            loading={checkout.submitting || finished}
            disabled={!canPlaceOrder && !checkout.submitting && !finished}
            onPress={() => void handlePlaceOrder()}
          />
        </TotalBar>
      </View>
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  screen: { flex: 1 },
  content: { flex: 1 },
  scrollContent: { paddingHorizontal: spacing.md, paddingBottom: spacing.lg },
  sectionTitle: { ...typography.heading, color: colors.text, marginTop: spacing.md, marginBottom: spacing.sm },
  card: { backgroundColor: colors.cardBackground, borderRadius: borderRadius.lg, padding: spacing.md, borderWidth: 1, borderColor: colors.border },
  addressHeader: { minHeight: 44, flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: spacing.sm, marginTop: -spacing.sm },
  changeButton: { minWidth: 44, minHeight: 44, alignItems: "flex-end", justifyContent: "center" },
  changeText: { ...typography.buttonSmall, color: colors.primary },
  addressLine: { ...typography.body, color: colors.text },
  noAddressCard: { alignItems: "flex-start" },
  noAddressTitle: { ...typography.heading, color: colors.text },
  noAddressText: { ...typography.body, color: colors.textMuted, marginTop: spacing.xs, marginBottom: spacing.md },
  item: { paddingVertical: 2 },
  itemBorder: { marginTop: 12, paddingTop: 12, borderTopWidth: 1, borderTopColor: colors.border },
  itemRow: { flexDirection: "row" },
  itemAmounts: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", justifyContent: "space-between", columnGap: spacing.sm, marginTop: spacing.xs },
  itemImage: { width: 64, height: 64, borderRadius: borderRadius.md, overflow: "hidden", backgroundColor: colors.warmCreamDark, alignItems: "center", justifyContent: "center" },
  itemContent: { flex: 1, minWidth: 0, paddingLeft: 12, justifyContent: "center" },
  itemName: { ...typography.label, color: colors.text },
  itemQty: { ...typography.small, color: colors.textMuted },
  itemTotal: { ...typography.price, color: colors.text },
  itemShortage: { ...typography.label, color: colors.errorText, marginTop: spacing.xs },
  skeletonLine: { marginTop: spacing.sm },
  notice: { marginTop: spacing.md },
  group: { gap: spacing.sm },
});
