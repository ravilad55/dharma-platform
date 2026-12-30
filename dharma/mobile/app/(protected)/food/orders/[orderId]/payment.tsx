import React from "react";
import { ScrollView, StyleSheet, View } from "react-native";
import { Redirect, router, useLocalSearchParams } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";

import type { FoodOrder } from "../../../../../src/api/foodOrders";
import { colors, DharmaButton, Notice, spacing } from "../../../../../src/design-system";
import { foodConfirmationRoute, foodOrderRoute, foodOrdersRoute, paramText } from "../../../../../src/features/food/foodRoutes";
import { Card, Row } from "../../../../../src/features/food/order/OrderParts";
import { WithOrder } from "../../../../../src/features/food/order/OrderScreen";
import { endedAtOutlet, isUnderWay, orderProblemText, paymentText, timeText } from "../../../../../src/features/food/order/orderText";
import { ResultHead } from "../../../../../src/features/food/order/ResultHead";
import { foodOrderKeys, NoPaymentComponent, useFoodOrder, useFoodPayment } from "../../../../../src/features/food/order/useFoodOrders";
import { useKeepFresh } from "../../../../../src/features/food/useFood";
import { ScreenHeader } from "../../../../../src/features/marketplace/ScreenHeader";
import { formatMinor } from "../../../../../src/utils/money";

const goBack = () => (router.canGoBack() ? router.back() : router.replace(foodOrdersRoute));

/** Paying an online order, and what came of it. Everything on this screen is the answer of the server: the app never decides that an order is paid. */
export default function FoodPaymentScreen() {
  const orderId = paramText(useLocalSearchParams<{ orderId?: string | string[] }>().orderId);
  const query = useFoodOrder(orderId);
  useKeepFresh(foodOrderKeys.one(orderId));
  const payment = useFoodPayment(orderId, query.data);
  if (query.data?.status === "placed") return <Redirect href={foodConfirmationRoute(orderId)} />;
  // The payment is long over: the order itself says how it went on.
  if (query.data && (isUnderWay(query.data) || query.data.status === "completed" || endedAtOutlet(query.data))) return <Redirect href={foodOrderRoute(orderId)} />;
  return (
    <SafeAreaView style={styles.safeArea}>
      <ScreenHeader title="Payment" onBack={goBack} />
      <WithOrder query={query} orderId={orderId}>{(order) => (order.status === "pending_payment" ? <Open order={order} payment={payment} /> : <Over order={order} />)}</WithOrder>
    </SafeAreaView>
  );
}

function Open({ order, payment }: { order: FoodOrder; payment: ReturnType<typeof useFoodPayment> }) {
  const { paying, error, waiting, pay, checkNow } = payment;
  const total = formatMinor(order.totalMinor, order.currency);
  const until = timeText(order.paymentExpiresAt);
  const failed = order.paymentStatus === "failed";
  return (
    <>
      <ScrollView testID="food-payment" contentContainerStyle={styles.content} showsVerticalScrollIndicator={false}>
        {waiting ? (
          <ResultHead look="waiting" title="Waiting for the payment" text={`We have no confirmation yet. If you have paid, please do not pay again: this page changes by itself. Otherwise you can pay until ${until}.`} />
        ) : failed ? (
          <ResultHead look="over" title="The payment failed" text={`Your order is still kept. You can try again until ${until}.`} />
        ) : (
          <ResultHead look="waiting" title={`Pay ${total}`} text={`Your order counts as soon as it is paid. Please pay by ${until}, otherwise it ends by itself.`} />
        )}
        {error ? <Notice testID="food-payment-error" tone="error" message={error instanceof NoPaymentComponent ? "This version of the app cannot open the payment page. Please update the app." : orderProblemText(error, "The payment could not be started or checked.")} /> : null}
        <Card>
          <Row label="Place" value={order.outlet.name} />
          <Row label="Order number" value={order.reference} />
          <Row label="Total to pay" value={total} strong testID="payment-total" />
        </Card>
      </ScrollView>
      <View style={styles.actions}>
        {waiting ? <DharmaButton testID="food-payment-check" title="Check Payment" loading={paying} onPress={() => void checkNow()} /> : null}
        <DharmaButton testID="food-payment-pay" title={waiting ? "Open Payment Again" : failed ? `Try Again, ${total}` : `Pay ${total}`} variant={waiting ? "outline" : "primary"} loading={paying && !waiting} disabled={paying} onPress={() => void pay()} />
      </View>
    </>
  );
}

/** Not paid in time, or paid without a valid order. */
function Over({ order }: { order: FoodOrder }) {
  const text = order.paymentInReview
    ? "Your payment has arrived, but this order could not be accepted. Dharma is checking the payment. Please do not pay again."
    : "The order was not paid in time, so it was not passed on. Your food cart is empty now. You can order again at any time.";
  return (
    <>
      <ScrollView testID="food-payment-over" contentContainerStyle={styles.content} showsVerticalScrollIndicator={false}>
        <ResultHead look="over" title={order.status === "expired" ? "The time to pay is over" : "This order was cancelled"} text={text} />
        <Card>
          <Row label="Order number" value={order.reference} />
          <Row label="Payment" value={paymentText(order)} testID="payment-over-status" />
        </Card>
      </ScrollView>
      <View style={styles.actions}>
        <DharmaButton testID="payment-over-view" title="View Order" onPress={() => router.replace(foodOrderRoute(order.id))} />
        <DharmaButton testID="payment-over-food" title="Back to Food" variant="outline" onPress={() => router.dismissTo("/(protected)/food")} />
      </View>
    </>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  content: { flexGrow: 1, gap: spacing.md, paddingHorizontal: spacing.md, paddingBottom: spacing.lg },
  actions: { gap: 12, paddingHorizontal: spacing.md, paddingVertical: 12, borderTopWidth: 1, borderTopColor: colors.border },
});
