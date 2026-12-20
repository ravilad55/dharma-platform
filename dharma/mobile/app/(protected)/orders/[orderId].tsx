import React, { useState } from "react";
import { RefreshControl, ScrollView, StyleSheet, Text, View } from "react-native";
import { Redirect, router, useLocalSearchParams } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";
import { useQuery } from "@tanstack/react-query";

import { getErrorMessage, getErrorStatus } from "../../../src/api/errors";
import { getOrder, type OrderDetails, type OrderItem } from "../../../src/api/orders";
import { useAuthStore } from "../../../src/auth/store";
import { borderRadius, colors, DharmaButton, DharmaStatusBadge, ErrorState, LineIcon, Skeleton, spacing } from "../../../src/design-system";
import { PriceSummary } from "../../../src/features/cart/PriceSummary";
import { ScreenHeader } from "../../../src/features/marketplace/ScreenHeader";
import { useProduct } from "../../../src/features/marketplace/useProduct";
import { buildAddressLines } from "../../../src/features/orders/addressFormat";
import { formatOrderDate, formatQuantityLine } from "../../../src/features/orders/orderFormat";
import { canCustomerCancel, getOrderStatusDescription, getOrderStatusPresentation, isCancelledOrder } from "../../../src/features/orders/orderStatus";
import { useCancelOrder } from "../../../src/features/orders/useCancelOrder";
import { ProductImage } from "../../../src/features/samagri/ProductImage";
import { formatMoney } from "../../../src/utils/money";

const goBack = () => (router.canGoBack() ? router.back() : router.replace("/(protected)/orders"));

export default function OrderDetailsScreen() {
  const status = useAuthStore((state) => state.status);
  const params = useLocalSearchParams<{ orderId?: string | string[] }>();
  const orderId = Array.isArray(params.orderId) ? params.orderId[0] : params.orderId;
  const order = useQuery({ queryKey: ["order", orderId], queryFn: () => getOrder(orderId ?? ""), enabled: status === "authenticated" && Boolean(orderId) });

  if (status === "unauthenticated") return <Redirect href="/(public)/login" />;

  const renderContent = () => {
    const missing = !orderId || getErrorStatus(order.error) === 404;
    if (missing) {
      return (
        <View style={styles.centred}>
          <ErrorState testID="order-error" title="Order not found" message="This order could not be found. It may belong to another account." />
        </View>
      );
    }
    if (order.data) return <Details key={orderId} order={order.data} outdated={order.isError} refreshing={order.isRefetching} onRefresh={() => void order.refetch()} />;
    if (order.isError) {
      return (
        <View style={styles.centred}>
          <ErrorState testID="order-error" title="Unable to load this order" message={getErrorMessage(order.error, "This order could not be loaded. Please try again.")} onRetry={() => void order.refetch()} />
        </View>
      );
    }
    return <OrderDetailsSkeleton />;
  };

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right", "bottom"]}>
      <ScreenHeader title="Order Details" backLabel="Go back to orders" onBack={goBack} />
      <View style={styles.fill}>{renderContent()}</View>
    </SafeAreaView>
  );
}

function Details({ order, outdated, refreshing, onRefresh }: { order: OrderDetails; outdated: boolean; refreshing: boolean; onRefresh: () => void }) {
  const status = getOrderStatusPresentation(order.status);
  const created = formatOrderDate(order.createdAtUtc);
  const updated = formatOrderDate(order.updatedAtUtc);
  const [name, ...addressLines] = buildAddressLines(order.address);
  return (
    <ScrollView
      testID="order-details"
      contentContainerStyle={styles.content}
      showsVerticalScrollIndicator={false}
      refreshControl={<RefreshControl refreshing={refreshing} onRefresh={onRefresh} colors={[colors.primary]} tintColor={colors.primary} />}
    >
      {outdated ? <Text style={styles.warning} testID="order-outdated" accessibilityRole="alert">This order could not be updated. Its status may have changed. Pull down to try again.</Text> : null}
      <View style={styles.card}>
        <Text style={styles.number} accessibilityRole="header">Order #{order.orderNumber}</Text>
        <Text style={styles.muted}>{created}</Text>
        <View style={styles.status} accessibilityLiveRegion="polite">
          <DharmaStatusBadge label={status.label} tone={status.tone} testID="order-status" />
          <Text style={styles.description}>{getOrderStatusDescription(order.status)}</Text>
          {updated && updated !== created ? <Text style={styles.muted}>Last updated on {updated}</Text> : null}
        </View>
        <Cancellation order={order} />
      </View>

      <Text style={styles.sectionTitle} accessibilityRole="header">Items</Text>
      <View style={styles.card}>
        {order.items.map((item, index) => <ItemRow key={`${item.productId}-${item.sku}`} item={item} first={index === 0} />)}
      </View>

      <Text style={styles.sectionTitle} accessibilityRole="header">Price Summary</Text>
      <PriceSummary subtotal={order.subtotal} delivery={order.deliveryCharge} serviceCharge={order.serviceCharge} total={order.total} totalLabel="Order Total" currency={order.currency} />

      <Text style={styles.sectionTitle} accessibilityRole="header">Delivery Address</Text>
      <View style={styles.card}>
        <View style={styles.addressName}>
          <LineIcon name="pin" size={20} color={colors.primary} />
          <Text style={styles.name}>{name}</Text>
        </View>
        {addressLines.map((line, index) => <Text key={index} style={styles.addressLine}>{line}</Text>)}
      </View>
    </ScrollView>
  );
}

/** Offered only while the server allows it. The result stays on the screen when the new status has taken the button away. */
function Cancellation({ order }: { order: OrderDetails }) {
  const { pending, succeeded, errorMessage, cancel } = useCancelOrder(order.id);
  const [asking, setAsking] = useState(false);
  const cancelled = isCancelledOrder(order.status);

  if (cancelled) return succeeded ? <Text style={styles.success} testID="cancel-success" accessibilityRole="alert">Your order was cancelled.</Text> : null;
  return (
    <>
      {errorMessage ? <Text style={styles.error} testID="cancel-error" accessibilityRole="alert">{errorMessage}</Text> : null}
      {!canCustomerCancel(order.status) ? null : asking || pending ? (
        <View style={styles.question}>
          <Text style={styles.questionText}>Do you want to cancel this order? This cannot be undone.</Text>
          <DharmaButton title="Yes, Cancel Order" testID="cancel-confirm" size="medium" loading={pending} onPress={() => { setAsking(false); cancel(); }} />
          <DharmaButton title="Keep Order" testID="cancel-keep" variant="outline" size="medium" disabled={pending} onPress={() => setAsking(false)} />
        </View>
      ) : (
        <DharmaButton title="Cancel Order" testID="cancel-order" variant="outline" size="medium" style={styles.cancel} onPress={() => setAsking(true)} />
      )}
    </>
  );
}

/** Name, quantity and price as they were ordered. The photo is the one that the catalogue has now, if it still has the product. */
function ItemRow({ item, first }: { item: OrderItem; first: boolean }) {
  const { product } = useProduct(item.productId);
  return (
    <View style={[styles.item, !first && styles.itemBorder]} testID={`order-item-${item.productId}`}>
      <View style={styles.image}><ProductImage imageReference={product?.imageUrl} /></View>
      <View style={styles.fill}>
        <Text style={styles.itemName} numberOfLines={2}>{item.productName}</Text>
        <Text style={styles.muted} numberOfLines={1}>{item.sku}</Text>
        <View style={styles.amounts}>
          <Text style={styles.muted}>{formatQuantityLine(item.quantity, item.unitPrice, item.currency)}</Text>
          <Text style={styles.itemTotal}>{formatMoney(item.lineTotal, item.currency)}</Text>
        </View>
      </View>
    </View>
  );
}

function OrderDetailsSkeleton() {
  return (
    <View testID="order-loading" accessibilityLabel="Loading order details" style={styles.content}>
      <View style={[styles.card, styles.skeleton]}>
        <Skeleton width="60%" height={20} accessibilityLabel="Loading order number" />
        <Skeleton width="36%" height={14} accessibilityLabel="Loading order date" />
        <Skeleton width={110} height={28} radius={borderRadius.full} accessibilityLabel="Loading order status" />
      </View>
      {[0, 1].map((index) => (
        <View key={index} style={[styles.card, styles.skeletonItem]}>
          <Skeleton width={64} height={64} radius={borderRadius.md} accessibilityLabel="Loading product image" />
          <View style={[styles.fill, styles.skeleton]}>
            <Skeleton width="72%" height={16} accessibilityLabel="Loading product name" />
            <Skeleton width="55%" height={14} accessibilityLabel="Loading quantity and price" />
          </View>
        </View>
      ))}
    </View>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  fill: { flex: 1, minWidth: 0 },
  centred: { flex: 1, justifyContent: "center" },
  content: { paddingHorizontal: spacing.md, paddingTop: spacing.xs, paddingBottom: spacing.lg, gap: 12 },
  card: { padding: spacing.md, borderRadius: borderRadius.lg, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.white },
  number: { fontFamily: "Inter", color: colors.text, fontSize: 18, fontWeight: "800" },
  muted: { fontFamily: "Inter", color: colors.textMuted, fontSize: 14, marginTop: 2 },
  status: { marginTop: 12, gap: 6 },
  description: { fontFamily: "Inter", color: colors.text, fontSize: 15, lineHeight: 21 },
  cancel: { marginTop: spacing.md },
  question: { marginTop: spacing.md, gap: spacing.sm },
  questionText: { fontFamily: "Inter", color: colors.text, fontSize: 15, lineHeight: 21, fontWeight: "600" },
  success: { marginTop: 12, padding: 12, borderRadius: borderRadius.md, overflow: "hidden", backgroundColor: colors.greenLight, color: colors.greenText, fontFamily: "Inter", fontSize: 14, fontWeight: "600" },
  error: { marginTop: 12, padding: 12, borderRadius: borderRadius.md, overflow: "hidden", backgroundColor: colors.errorLight, color: colors.errorText, fontFamily: "Inter", fontSize: 14, lineHeight: 20, fontWeight: "600" },
  warning: { padding: 12, borderRadius: borderRadius.md, overflow: "hidden", backgroundColor: colors.saffronLight, color: colors.saffronText, fontFamily: "Inter", fontSize: 14, lineHeight: 20 },
  sectionTitle: { fontFamily: "Inter", color: colors.text, fontSize: 17, fontWeight: "800", marginTop: spacing.sm },
  item: { flexDirection: "row", gap: 12 },
  itemBorder: { marginTop: 12, paddingTop: 12, borderTopWidth: 1, borderTopColor: colors.border },
  image: { width: 64, height: 64, borderRadius: borderRadius.md, overflow: "hidden", backgroundColor: colors.warmCreamDark },
  itemName: { fontFamily: "Inter", color: colors.text, fontSize: 15, lineHeight: 21, fontWeight: "700" },
  itemTotal: { fontFamily: "Inter", color: colors.text, fontSize: 16, fontWeight: "800" },
  amounts: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", justifyContent: "space-between", columnGap: spacing.sm },
  addressName: { flexDirection: "row", alignItems: "center", gap: spacing.sm, marginBottom: spacing.xs },
  name: { flexShrink: 1, fontFamily: "Inter", color: colors.text, fontSize: 16, fontWeight: "700" },
  addressLine: { fontFamily: "Inter", color: colors.text, fontSize: 15, lineHeight: 22 },
  skeleton: { gap: 10 },
  skeletonItem: { flexDirection: "row", gap: 12 },
});
