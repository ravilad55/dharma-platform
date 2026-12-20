import React from "react";
import { ScrollView, StyleSheet, Text, View } from "react-native";
import { Redirect, router, useLocalSearchParams } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import Svg, { Circle, Path } from "react-native-svg";

import { getErrorStatus } from "../../../../src/api/errors";
import { getOrder, type OrderAddress, type OrderCreated } from "../../../../src/api/orders";
import { useAuthStore } from "../../../../src/auth/store";
import { borderRadius, colors, DharmaButton, DharmaStatusBadge, ErrorState, LineIcon, Skeleton, spacing } from "../../../../src/design-system";
import { createdOrderKey } from "../../../../src/features/orders/createdOrder";
import { formatCountry, formatOrderDate } from "../../../../src/features/orders/orderFormat";
import { getOrderStatusPresentation, isCancelledOrder } from "../../../../src/features/orders/orderStatus";
import { formatMoney } from "../../../../src/utils/money";

const openShop = () => router.replace("/(protected)/samagri");

/**
 * The result of a checkout. It only needs the id in the route and shows what the server says about that order, so opening it again, also after
 * the order has moved on, is always right. It never places, repeats or changes an order.
 */
export default function OrderConfirmationScreen() {
  const signedIn = useAuthStore((state) => state.status === "authenticated");
  const signedOut = useAuthStore((state) => state.status === "unauthenticated");
  const params = useLocalSearchParams<{ orderId?: string | string[] }>();
  const orderId = Array.isArray(params.orderId) ? params.orderId[0] : params.orderId;
  const order = useQuery({ queryKey: ["order", orderId], queryFn: () => getOrder(orderId ?? ""), enabled: signedIn && Boolean(orderId) });
  // The answer of the checkout itself, if this screen was opened by it.
  const created = useQueryClient().getQueryData<OrderCreated>(createdOrderKey(orderId ?? ""));

  if (signedOut) return <Redirect href="/(public)/login" />;

  const openOrder = () => router.navigate(`/(protected)/orders/${orderId}`);

  const renderContent = () => {
    if (order.data) {
      const { data } = order;
      const status = getOrderStatusPresentation(data.status);
      return (
        <>
          {isCancelledOrder(data.status) ? (
            <Result title="This order was cancelled" text="It will not be delivered. You can order again at any time." />
          ) : (
            <Result success title="Order placed successfully" text="Thank you. The shop has received your order." />
          )}
          <View style={styles.card}>
            <Row label="Order Number" value={data.orderNumber} />
            <Row label="Order Date" value={formatOrderDate(data.createdAtUtc)} />
            <View style={styles.row}>
              <Text style={styles.label}>Status</Text>
              <DharmaStatusBadge label={status.label} tone={status.tone} />
            </View>
            <View style={styles.divider} />
            <Row label="Order Total" value={formatMoney(data.total, data.currency)} strong />
          </View>
          <Address address={data.address} />
        </>
      );
    }
    if (order.isError && created?.orderNumber) {
      return (
        <View testID="confirmation-partial" style={styles.group}>
          <Result success title="Order placed successfully" text="Your order is saved. Its status and address could not be loaded right now." />
          <View style={styles.card}>
            <Row label="Order Number" value={created.orderNumber} />
            <Row label="Order Date" value={formatOrderDate(created.createdAtUtc)} />
            <View style={styles.divider} />
            <Row label="Order Total" value={formatMoney(created.total, created.currency)} strong />
          </View>
          <DharmaButton title="Try Again" variant="outline" size="medium" loading={order.isFetching} onPress={() => void order.refetch()} />
        </View>
      );
    }
    if (!orderId || (order.isError && getErrorStatus(order.error) === 404)) {
      return <ErrorState testID="confirmation-error" title="Order not found" message="This order could not be found. It may belong to another account." />;
    }
    if (order.isError) {
      return <ErrorState testID="confirmation-error" title="Unable to load this order" message="Nothing has changed about your order. Please check your connection and try again." onRetry={() => void order.refetch()} />;
    }
    return <ConfirmationSkeleton />;
  };

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right", "bottom"]}>
      <ScrollView contentContainerStyle={styles.content} testID="order-confirmation">{renderContent()}</ScrollView>
      <View style={styles.actions}>
        {orderId ? <DharmaButton title="View Order" onPress={openOrder} /> : null}
        <DharmaButton title="Continue Shopping" variant="outline" onPress={openShop} />
      </View>
    </SafeAreaView>
  );
}

function Result({ title, text, success = false }: { title: string; text: string; success?: boolean }) {
  return (
    <View style={styles.result} accessibilityLiveRegion="polite">
      <Svg width={96} height={96} viewBox="0 0 96 96" accessibilityElementsHidden importantForAccessibility="no-hide-descendants">
        <Circle cx={48} cy={48} r={46} fill={success ? colors.greenLight : colors.warmCreamDark} />
        <Circle cx={48} cy={48} r={34} fill={success ? colors.green : colors.textSubtle} />
        <Path d={success ? "M33 49l10.5 10.5L64 38" : "M37 37l22 22M59 37L37 59"} stroke={colors.white} strokeWidth={6} strokeLinecap="round" strokeLinejoin="round" fill="none" />
      </Svg>
      <Text style={styles.title} accessibilityRole="header">{title}</Text>
      <Text style={styles.text}>{text}</Text>
    </View>
  );
}

function Row({ label, value, strong = false }: { label: string; value: string; strong?: boolean }) {
  return (
    <View style={styles.row} accessible accessibilityLabel={`${label}, ${value}`}>
      <Text style={[styles.label, strong && styles.strong]}>{label}</Text>
      <Text style={[styles.value, strong && styles.strong]}>{value}</Text>
    </View>
  );
}

function Address({ address }: { address: OrderAddress }) {
  const lines = [address.contactPhone, address.addressLine1, address.addressLine2, `${address.city}, ${address.state} ${address.postalCode}`, formatCountry(address.country)].filter((line) => line?.trim());
  return (
    <View style={styles.card} testID="confirmation-address">
      <View style={styles.addressTitle}>
        <LineIcon name="pin" size={20} color={colors.primary} />
        <Text style={styles.sectionTitle} accessibilityRole="header">Delivery Address</Text>
      </View>
      <Text style={styles.value}>{address.contactName}</Text>
      {lines.map((line, index) => <Text key={index} style={styles.addressLine}>{line}</Text>)}
    </View>
  );
}

function ConfirmationSkeleton() {
  return (
    <View testID="confirmation-loading" accessibilityLabel="Loading your order" style={styles.group}>
      <View style={styles.result}>
        <Skeleton width={96} height={96} radius={48} accessibilityLabel="Loading result" />
        <Skeleton width={220} height={24} style={styles.title} accessibilityLabel="Loading title" />
      </View>
      <View style={[styles.card, styles.group]}>
        {[0, 1, 2, 3].map((index) => <Skeleton key={index} width="100%" height={18} accessibilityLabel="Loading order information" />)}
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  content: { flexGrow: 1, padding: spacing.md, gap: spacing.md },
  group: { gap: spacing.md },
  result: { alignItems: "center", paddingTop: spacing.xl, paddingBottom: spacing.sm },
  title: { fontFamily: "Inter", color: colors.text, fontSize: 23, fontWeight: "800", textAlign: "center", marginTop: spacing.md },
  text: { fontFamily: "Inter", color: colors.textMuted, fontSize: 15, lineHeight: 22, textAlign: "center", marginTop: spacing.sm },
  card: { padding: spacing.md, borderRadius: borderRadius.lg, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.white },
  row: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", justifyContent: "space-between", columnGap: spacing.sm, paddingVertical: 6 },
  label: { fontFamily: "Inter", color: colors.textMuted, fontSize: 15 },
  value: { flexShrink: 1, fontFamily: "Inter", color: colors.text, fontSize: 15, fontWeight: "700" },
  strong: { color: colors.text, fontSize: 18, fontWeight: "800" },
  divider: { height: 1, backgroundColor: colors.border, marginVertical: spacing.sm },
  addressTitle: { flexDirection: "row", alignItems: "center", gap: spacing.sm, marginBottom: spacing.sm },
  sectionTitle: { fontFamily: "Inter", color: colors.text, fontSize: 16, fontWeight: "800" },
  addressLine: { fontFamily: "Inter", color: colors.text, fontSize: 15, lineHeight: 22 },
  actions: { gap: 12, paddingHorizontal: spacing.md, paddingVertical: 12, borderTopWidth: 1, borderTopColor: colors.border },
});
