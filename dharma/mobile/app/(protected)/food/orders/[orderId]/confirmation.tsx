import React from "react";
import { ScrollView, StyleSheet, View } from "react-native";
import { Redirect, router, useLocalSearchParams } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";

import { colors, DharmaButton, spacing } from "../../../../../src/design-system";
import { foodOrderRoute, foodPaymentRoute, paramText } from "../../../../../src/features/food/foodRoutes";
import { OrderPlace } from "../../../../../src/features/food/order/OrderDetails";
import { Card, Row } from "../../../../../src/features/food/order/OrderParts";
import { WithOrder } from "../../../../../src/features/food/order/OrderScreen";
import { isUnderWay, momentText, paymentText } from "../../../../../src/features/food/order/orderText";
import { ResultHead } from "../../../../../src/features/food/order/ResultHead";
import { useFoodOrder } from "../../../../../src/features/food/order/useFoodOrders";
import { formatMinor } from "../../../../../src/utils/money";

/** The result of an order. It shows what the server says about this order now and never places or changes one, so it can be opened again. */
export default function FoodConfirmationScreen() {
  const orderId = paramText(useLocalSearchParams<{ orderId?: string | string[] }>().orderId);
  const query = useFoodOrder(orderId);
  if (query.data?.status === "pending_payment") return <Redirect href={foodPaymentRoute(orderId)} />;
  return (
    <SafeAreaView style={styles.safeArea}>
      <WithOrder query={query} orderId={orderId}>
        {(order) => (
          <ScrollView testID="food-confirmation" contentContainerStyle={styles.content} showsVerticalScrollIndicator={false}>
            {isUnderWay(order) || order.status === "completed" ? (
              <ResultHead look="done" title="Order received" text={`Dharma has received your order for ${order.outlet.name}.`} />
            ) : (
              <ResultHead look="over" title="This order is not active" text="Its details say what has happened." />
            )}
            <Card>
              <Row label="Order number" value={order.reference} testID="confirmation-reference" />
              <Row label="Ordered" value={momentText(order.createdAt)} />
              <Row label="Total" value={formatMinor(order.totalMinor, order.currency)} strong testID="confirmation-total" />
              <Row label="Payment" value={paymentText(order)} testID="confirmation-payment" />
            </Card>
            <OrderPlace order={order} />
          </ScrollView>
        )}
      </WithOrder>
      <View style={styles.actions}>
        {orderId ? <DharmaButton testID="confirmation-view" title="View Order" onPress={() => router.navigate(foodOrderRoute(orderId))} /> : null}
        <DharmaButton testID="confirmation-food" title="Back to Food" variant="outline" onPress={() => router.dismissTo("/(protected)/food")} />
      </View>
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  content: { flexGrow: 1, gap: spacing.md, paddingHorizontal: spacing.md, paddingBottom: spacing.lg },
  actions: { gap: 12, paddingHorizontal: spacing.md, paddingVertical: 12, borderTopWidth: 1, borderTopColor: colors.border },
});
