import React, { useState } from "react";
import { RefreshControl, ScrollView, StyleSheet, Text } from "react-native";
import { router, useLocalSearchParams } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";

import type { FoodOrder } from "../../../../../src/api/foodOrders";
import { colors, DharmaButton, DharmaStatusBadge, Notice, spacing, typography } from "../../../../../src/design-system";
import { NotUpToDate } from "../../../../../src/features/food/FoodParts";
import { foodOrdersRoute, foodPaymentRoute, paramText } from "../../../../../src/features/food/foodRoutes";
import { OrderContent, OrderHistory, OrderPlace } from "../../../../../src/features/food/order/OrderDetails";
import { Card, Row, Section } from "../../../../../src/features/food/order/OrderParts";
import { WithOrder } from "../../../../../src/features/food/order/OrderScreen";
import { fulfilmentText, isUnderWay, methodText, momentText, paymentText, progressText, statusText, timeText } from "../../../../../src/features/food/order/orderText";
import { foodOrderKeys, ORDER_REFRESH_MS, useFoodOrder } from "../../../../../src/features/food/order/useFoodOrders";
import { problemOf, problemText, useKeepFresh } from "../../../../../src/features/food/useFood";
import { ScreenHeader } from "../../../../../src/features/marketplace/ScreenHeader";

const goBack = () => (router.canGoBack() ? router.back() : router.replace(foodOrdersRoute));

export default function FoodOrderScreen() {
  const orderId = paramText(useLocalSearchParams<{ orderId?: string | string[] }>().orderId);
  const query = useFoodOrder(orderId);
  useKeepFresh(foodOrderKeys.one(orderId), query.data && isUnderWay(query.data) ? ORDER_REFRESH_MS : undefined);
  const [refreshing, setRefreshing] = useState(false);
  const problem = problemOf(query.error);
  const refresh = async () => {
    setRefreshing(true);
    await query.refetch();
    setRefreshing(false);
  };
  return (
    <SafeAreaView style={styles.safeArea}>
      <ScreenHeader title="Food Order" backLabel="Go back to the food orders" onBack={goBack} />
      <WithOrder query={query} orderId={orderId}>
        {(order) => (
          <ScrollView testID="food-order" contentContainerStyle={styles.content} showsVerticalScrollIndicator={false} refreshControl={<RefreshControl refreshing={refreshing} onRefresh={() => void refresh()} colors={[colors.primary]} tintColor={colors.primary} />}>
            {query.isRefetchError && problem && problem !== "missing" ? <NotUpToDate message={problemText[problem]} onRetry={() => void query.refetch()} /> : null}
            <Head order={order} />
            <OrderHistory order={order} />
            <OrderPlace order={order} />
            <OrderContent order={order} />
          </ScrollView>
        )}
      </WithOrder>
    </SafeAreaView>
  );
}

function Head({ order }: { order: FoodOrder }) {
  const status = statusText(order);
  const progress = progressText(order);
  const [method, payment] = [methodText(order), paymentText(order)];
  return (
    <>
      <Card style={styles.group}>
        <Text style={styles.name} accessibilityRole="header">{order.outlet.name}</Text>
        <DharmaStatusBadge testID="food-order-status" label={status.label} tone={status.tone} />
        {progress ? <Text testID="food-order-progress" style={styles.text} accessibilityLiveRegion="polite">{progress}</Text> : null}
        <Text style={styles.small}>{order.reference} · {momentText(order.createdAt)} · {fulfilmentText(order.fulfilment)}</Text>
      </Card>
      <Section title="Payment">
        <Card style={styles.group}>
          <Row label="Method" value={method} />
          {payment === method ? null : <Row label="Status" value={payment} testID="food-payment-status" />}
          {order.paymentInReview ? <Notice testID="food-payment-review" tone="warning" message="Please do not pay again for this order." /> : null}
          {order.status === "pending_payment" ? (
            <>
              <Text style={styles.text}>The order counts only after it is paid. Please pay by {timeText(order.paymentExpiresAt)}.</Text>
              <DharmaButton testID="food-order-pay" title={order.paymentStatus === "initiated" ? "Check Payment" : "Pay Now"} onPress={() => router.push(foodPaymentRoute(order.id))} />
            </>
          ) : null}
        </Card>
      </Section>
    </>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  content: { gap: spacing.md, paddingHorizontal: spacing.md, paddingBottom: spacing.xl },
  group: { gap: spacing.sm },
  name: { ...typography.heading, color: colors.text },
  text: { ...typography.body, color: colors.text },
  small: { ...typography.small, color: colors.textMuted },
});
