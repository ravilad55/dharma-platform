import React, { useEffect, useRef, useState } from "react";
import { ScrollView, StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";
import { useQuery, useQueryClient } from "@tanstack/react-query";

import { getAddresses } from "../../../src/api/addresses";
import { getErrorCode } from "../../../src/api/errors";
import type { FoodCart } from "../../../src/api/foodCart";
import type { FoodFulfilment, FoodOrder, FoodPaymentMethod, FoodQuote } from "../../../src/api/foodOrders";
import { colors, ConfirmDialog, DharmaButton, EmptyState, ErrorState, LineIcon, Notice, Skeleton, spacing, typography } from "../../../src/design-system";
import { AddressText, AddressTitle } from "../../../src/features/addresses/AddressText";
import { choicesText, lineProblemText, priceChangeText } from "../../../src/features/food/cartText";
import { foodCartRoute, foodConfirmationRoute, foodOrdersRoute, foodPaymentRoute } from "../../../src/features/food/foodRoutes";
import { AddressSheet } from "../../../src/features/food/order/AddressSheet";
import { addressForFood, useFoodAddressStore } from "../../../src/features/food/order/foodAddress";
import { AmountsCard, Card, Choice, CollectionText, DishLine, Section, TextLink } from "../../../src/features/food/order/OrderParts";
import { blockerText, cashProblemText, orderProblemText } from "../../../src/features/food/order/orderText";
import { canPayOnline } from "../../../src/features/food/order/paymentHandoff";
import { usePlaceFoodOrder } from "../../../src/features/food/order/placeOrder";
import { useFoodQuote, useOrderPlaced } from "../../../src/features/food/order/useFoodOrders";
import { useFoodPin } from "../../../src/features/food/pinStore";
import { problemOf, problemText, useKeepFresh } from "../../../src/features/food/useFood";
import { foodCartKey, useFoodCart } from "../../../src/features/food/useFoodCart";
import { ScreenHeader } from "../../../src/features/marketplace/ScreenHeader";
import { useOrderReviewStore } from "../../../src/features/orders/orderReviewStore";
import { formatMinor } from "../../../src/utils/money";

const toCart = () => (router.canGoBack() ? router.back() : router.replace(foodCartRoute));
const toFood = () => router.dismissTo("/(protected)/food");
type Placing = ReturnType<typeof usePlaceFoodOrder>;

/** The checkout for food. That of Pooja Samagri is order-review.tsx and knows nothing of this one. */
export default function FoodCheckoutScreen() {
  const cart = useFoodCart({ askWhenOpened: true });
  useKeepFresh(foodCartKey);
  const placing = usePlaceFoodOrder();
  const orderPlaced = useOrderPlaced();
  const [refusal, setRefusal] = useState<string | null>(null);
  // From the answer of the server until the next screen is there. Nothing can be ordered again in between.
  const [finished, setFinished] = useState(false);
  // Whether this screen sent the open request itself and still waits. Then the page stays as it is.
  const [first, setFirst] = useState(false);

  /** Null repeats the open request. */
  const place = async (wanted: { quoteId: string; paymentMethod: FoodPaymentMethod } | null) => {
    setRefusal(null);
    setFirst(wanted !== null);
    const result = await placing.place(wanted);
    if (result.kind === "ignored") return;
    setFirst(false);
    if (result.kind === "placed") {
      setFinished(true);
      leaveWith(result.order);
    } else if (result.kind === "refused") {
      setRefusal(orderProblemText(result.error, "Your order could not be placed."));
      void cart.refetch();
      if (getErrorCode(result.error) === "idempotency_conflict") router.replace(foodOrdersRoute);
    } else if (result.kind === "notSent") setRefusal("Your order could not be prepared on this device. Nothing was ordered. Please try again.");
  };
  const leaveWith = (order: FoodOrder) => {
    orderPlaced(order);
    router.replace(order.status === "pending_payment" ? foodPaymentRoute(order.id) : foodConfirmationRoute(order.id));
  };

  const content = () => {
    if (finished) return <Loading />;
    if (placing.restore === "failed") {
      return <ErrorState testID="checkout-restore-error" title="The checkout could not be opened" message="This device could not say whether an earlier order is still open. Please try again." onRetry={() => void placing.restoreAgain()} style={styles.fill} />;
    }
    if (placing.restore === "loading") return <Loading />;
    if (placing.open && !(first && placing.sending)) return <OpenOrder sending={placing.sending} onAgain={() => void place(null)} />;
    if (!cart.data) {
      const problem = problemOf(cart.error);
      return cart.isError ? <ErrorState testID="checkout-cart-error" title="Your food cart could not be loaded" message={problemText[problem && problem !== "missing" ? problem : "failed"]} onRetry={() => void cart.refetch()} style={styles.fill} /> : <Loading />;
    }
    if (cart.data.status !== "active") {
      const expired = cart.data.status === "expired";
      return (
        <View style={styles.fill}>
          {refusal ? <Notice testID="checkout-refusal" tone="error" message={refusal} style={styles.alone} /> : null}
          <EmptyState testID="checkout-no-cart" title={expired ? "Your food cart has expired" : "Your food cart is empty"} message={expired ? "Its dishes can no longer be ordered. Please start again." : "If you have just ordered, you find the order under My Orders."} icon={<LineIcon name="bowl" color={colors.primary} />} actionLabel={expired ? "Open Food Cart" : "Find Food"} onAction={expired ? toCart : toFood} style={styles.fill} />
        </View>
      );
    }
    return <Checkout cart={cart.data} placing={placing} refusal={refusal} onChanged={() => setRefusal(null)} onPlace={place} />;
  };

  return (
    <SafeAreaView style={styles.safeArea}>
      <ScreenHeader title="Food Checkout" subtitle={cart.data?.status === "active" && !finished ? cart.data.outlet?.name : undefined} backLabel="Go back to the food cart" onBack={toCart} />
      {content()}
    </SafeAreaView>
  );
}

/** The last request got no clear answer. A new order must wait, otherwise the customer could get two. */
function OpenOrder({ sending, onAgain }: { sending: boolean; onAgain: () => void }) {
  return (
    <View style={styles.open} testID="open-food-order">
      <Notice tone="warning" message="We could not confirm your last food order." />
      <Text style={styles.text}>It may have been placed already. Try again to find out: if it was, you see it. If it was not, it is placed now, unless its prices are out of date. It is never placed twice.</Text>
      <DharmaButton testID="open-food-order-again" title="Try Again" loading={sending} onPress={onAgain} />
      <DharmaButton testID="open-food-order-list" title="See My Food Orders" variant="outline" onPress={() => router.push(foodOrdersRoute)} />
    </View>
  );
}

type CheckoutProps = { cart: FoodCart; placing: Placing; refusal: string | null; onChanged: () => void; onPlace: (wanted: { quoteId: string; paymentMethod: FoodPaymentMethod }) => Promise<void> };

function Checkout({ cart, placing, refusal, onChanged, onPlace }: CheckoutProps) {
  const queryClient = useQueryClient();
  const scroll = useRef<ScrollView>(null);
  const { delivery, takeaway } = cart.outlet ?? { delivery: "not_offered", takeaway: "not_offered" };
  const [chosenWay, setChosenWay] = useState<FoodFulfilment | null>(null);
  const way = chosenWay ?? (delivery === "not_offered" && takeaway !== "not_offered" ? "takeaway" : "delivery");
  const [chosenMethod, setChosenMethod] = useState<FoodPaymentMethod | null>(null);
  const [asksForCash, setAsksForCash] = useState(false);
  const [showsAddresses, setShowsAddresses] = useState(false);

  const addressesQuery = useQuery({ queryKey: ["addresses"], queryFn: getAddresses });
  const pin = useFoodPin();
  const homeId = useOrderReviewStore((state) => state.selectedAddressId);
  const { addressId: chosenAddressId, choose: chooseAddress } = useFoodAddressStore();
  const addresses = addressesQuery.data ?? [];
  const address = addressForFood(addresses, chosenAddressId, pin.typed ? pin.pin : null, homeId);

  const locked = placing.sending;
  const request = way === "takeaway" ? { fulfilment: way } : address && pin.ready ? { fulfilment: way, addressId: address.id } : null;
  const { query, agree, renew } = useFoodQuote(request, cart.version, locked);
  const quote = query.data;

  // A refused order needs the present state of everything. The message is at the top, and the customer may have scrolled to the total.
  useEffect(() => {
    if (!refusal) return;
    renew();
    scroll.current?.scrollTo({ y: 0, animated: true });
  }, [refusal, renew]);
  // What the quote refuses, the cart and the address list on the device do not know yet.
  const code = getErrorCode(query.error);
  useEffect(() => {
    if (code === "address_not_found") void queryClient.invalidateQueries({ queryKey: ["addresses"] });
    if (code === "food_cart_empty" || code === "food_cart_expired") void queryClient.invalidateQueries({ queryKey: foodCartKey });
  }, [code, queryClient]);

  const cash = quote?.payment.cashOnDelivery ?? false;
  const online = (quote?.payment.online ?? false) && canPayOnline();
  const possible: FoodPaymentMethod[] = [...(cash ? (["cod"] as const) : []), ...(online ? (["online"] as const) : [])];
  // With only one possibility there is nothing to choose.
  const method = chosenMethod && possible.includes(chosenMethod) ? chosenMethod : possible.length === 1 ? possible[0] : null;

  const chooseWay = (next: FoodFulfilment) => {
    setChosenWay(next);
    onChanged();
  };
  const pickAddress = (id: string) => {
    chooseAddress(id);
    setShowsAddresses(false);
    onChanged();
  };
  const addAddress = () => {
    setShowsAddresses(false);
    router.push("/(protected)/address-create?from=food");
  };
  const order = () => {
    if (quote?.quoteId && method) void onPlace({ quoteId: quote.quoteId, paymentMethod: method });
  };

  const wayText = (state: string, offered: string) => (state === "not_offered" ? "Not offered by this place" : state === "closed" ? "Closed at the moment" : state === "not_taking_orders" ? "Not possible at the moment" : offered);
  const destination = () => {
    if (way === "takeaway") {
      return (
        <Section title="Collect from">
          <Card testID="food-collection">{quote ? <CollectionText outlet={quote.outlet} collection={quote.collection} /> : <Text style={styles.text}>{cart.outlet?.name}</Text>}</Card>
        </Section>
      );
    }
    if (addressesQuery.isPending) return <Skeleton height={96} accessibilityLabel="Loading addresses" />;
    if (!addressesQuery.data) return <ErrorState testID="checkout-addresses-error" title="Your addresses could not be loaded" message="Please try again in a moment." onRetry={() => void addressesQuery.refetch()} />;
    return (
      <Section title="Deliver to" action={address ? <TextLink testID="change-food-address" title="Change" label="Change delivery address" disabled={locked} onPress={() => setShowsAddresses(true)} /> : null}>
        {address ? (
          <Card testID="food-delivery-address">
            <AddressTitle label={address.label} isDefault={address.isDefault} />
            <AddressText address={address} />
          </Card>
        ) : (
          <Card testID="food-no-address" style={styles.group}>
            <Text style={styles.text}>Add an address, so that we can check whether this place delivers to you.</Text>
            <DharmaButton testID="food-add-address" title="Add Address" variant="outline" size="medium" onPress={addAddress} />
          </Card>
        )}
      </Section>
    );
  };

  const notices = (shown: FoodQuote) => (
    <>
      {shown.blockers.map((blocker) => <Notice key={blocker} testID={`blocker-${blocker}`} tone="warning" message={blockerText(blocker, shown)} />)}
      {shown.status === "needs_confirmation" && shown.totalMinor !== null ? (
        <Notice testID="food-price-changed" tone="warning" message={shown.previousTotalMinor === null ? "Prices have changed since you added these dishes. Please check the new total." : `The total has changed from ${formatMinor(shown.previousTotalMinor, shown.currency)} to ${formatMinor(shown.totalMinor, shown.currency)}.`} />
      ) : null}
    </>
  );

  const shownQuote = quote && !query.isError ? quote : undefined;
  const total = shownQuote?.totalMinor ?? null;
  const problem = problemOf(query.error);
  return (
    <>
      <ScrollView ref={scroll} testID="food-checkout" style={styles.fill} contentContainerStyle={styles.content} showsVerticalScrollIndicator={false}>
        {refusal ? <Notice testID="checkout-refusal" tone="error" message={refusal} /> : null}
        <Section title="How do you want it?">
          <View style={styles.group} accessibilityRole="radiogroup">
            <Choice testID="way-delivery" title="Delivery" text={wayText(delivery, "Brought to your address")} icon="pin" selected={way === "delivery"} disabled={locked || delivery === "not_offered"} onPress={() => chooseWay("delivery")} />
            <Choice testID="way-takeaway" title="Takeaway" text={wayText(takeaway, "You collect it yourself")} icon="shop" selected={way === "takeaway"} disabled={locked || takeaway === "not_offered"} onPress={() => chooseWay("takeaway")} />
          </View>
        </Section>
        {destination()}

        {query.isError ? (
          <ErrorState testID="quote-error" title="Your order could not be priced" message={code ? orderProblemText(query.error, "Please check your order.") : problemText[problem && problem !== "missing" ? problem : "failed"]} onRetry={renew} />
        ) : shownQuote ? (
          <>
            {notices(shownQuote)}
            {agree.isError ? <Notice testID="agree-error" tone="error" message={orderProblemText(agree.error, "The new total could not be accepted.")} /> : null}
            <Section title="Your dishes" action={<TextLink testID="change-dishes" title="Change" label="Change dishes" disabled={locked} onPress={toCart} />}>
              <Card>
                {shownQuote.items.map((line, index) => {
                  const change = line.problem ? null : priceChangeText(line, shownQuote.currency);
                  return (
                    <DishLine key={line.id} testID={`quote-line-${line.id}`} first={index === 0} name={line.name} choices={choicesText(line)} quantity={line.quantity} unitPriceMinor={line.unitPriceMinor} lineTotalMinor={line.lineTotalMinor} currency={shownQuote.currency}>
                      {line.problem ? <Text style={styles.problem}>{lineProblemText(line.problem)}</Text> : null}
                      {change ? <Text style={styles.change}>{change}</Text> : null}
                    </DishLine>
                  );
                })}
              </Card>
            </Section>
            <Section title="Price">
              <AmountsCard amounts={shownQuote} fulfilment={shownQuote.fulfilment} totalMinor={total} totalLabel="Total to pay" />
            </Section>
            {shownQuote.status === "blocked" ? null : (
              <Section title="How do you want to pay?">
                <View style={styles.group} accessibilityRole="radiogroup">
                  <Choice testID="pay-cod" title={way === "delivery" ? "Cash on delivery" : "Cash at pickup"} text={cash ? (way === "delivery" ? "Pay when the food arrives" : "Pay when you collect") : cashProblemText(shownQuote)} icon="cash" selected={method === "cod"} disabled={locked || !cash} onPress={() => setChosenMethod("cod")} />
                  <Choice testID="pay-online" title="Online payment" text={online ? "You have 10 minutes to pay after ordering" : "Not available yet"} icon="card" selected={method === "online"} disabled={locked || !online} onPress={() => setChosenMethod("online")} />
                </View>
                {possible.length === 0 ? <Notice testID="no-payment" tone="warning" message="This order cannot be paid at the moment, so it cannot be placed." /> : null}
              </Section>
            )}
          </>
        ) : request ? (
          <LoadingQuote />
        ) : null}
      </ScrollView>

      <View style={styles.bar} testID="checkout-bar">
        {total === null || !shownQuote ? null : (
          <View style={styles.total} accessible accessibilityLabel={`Total ${formatMinor(total, shownQuote.currency)}`}>
            <Text style={styles.caption}>Total</Text>
            <Text style={styles.amount} testID="checkout-total">{formatMinor(total, shownQuote.currency)}</Text>
          </View>
        )}
        <View style={styles.button}>
          {shownQuote?.status === "needs_confirmation" ? (
            <DharmaButton testID="agree-price" title="Accept New Total" loading={agree.isPending} disabled={query.isFetching} onPress={() => agree.mutate(shownQuote.quoteId!)} />
          ) : (
            <DharmaButton testID="place-food-order" title={method === "online" ? "Order and Pay" : shownQuote?.status === "ready" && possible.length > 1 && !method ? "Choose How to Pay" : "Place Order"} loading={placing.sending} disabled={shownQuote?.status !== "ready" || !method || query.isFetching} onPress={() => (method === "cod" ? setAsksForCash(true) : order())} />
          )}
        </View>
      </View>

      {shownQuote && total !== null ? (
        <ConfirmDialog
          visible={asksForCash && !placing.sending && shownQuote.status === "ready" && method === "cod"}
          testID="cash-dialog"
          title="Place this order?"
          message={way === "delivery" ? `You pay ${formatMinor(total, shownQuote.currency)} in cash when the food arrives. You cannot cancel the order in the app.` : `You collect the food at ${shownQuote.outlet.name} and pay ${formatMinor(total, shownQuote.currency)} in cash there. You cannot cancel the order in the app.`}
          confirmLabel="Yes, Place Order"
          cancelLabel="Not Now"
          confirmTestID="cash-yes"
          cancelTestID="cash-no"
          onConfirm={() => {
            setAsksForCash(false);
            order();
          }}
          onCancel={() => setAsksForCash(false)}
        />
      ) : null}
      {showsAddresses ? <AddressSheet addresses={addresses} selectedId={address?.id ?? null} onSelect={pickAddress} onAdd={addAddress} onClose={() => setShowsAddresses(false)} /> : null}
    </>
  );
}

function Loading() {
  return (
    <View testID="checkout-loading" style={styles.content}>
      <Skeleton height={72} accessibilityLabel="Loading checkout" />
      <Skeleton height={72} />
      <LoadingQuote />
    </View>
  );
}

function LoadingQuote() {
  return (
    <View testID="quote-loading" style={styles.group}>
      <Skeleton height={96} accessibilityLabel="Checking prices" />
      <Skeleton height={120} />
    </View>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  fill: { flex: 1 },
  content: { gap: spacing.md, paddingHorizontal: spacing.md, paddingBottom: spacing.xl },
  group: { gap: 12 },
  open: { gap: spacing.md, padding: spacing.md },
  alone: { marginHorizontal: spacing.md },
  text: { ...typography.body, color: colors.text },
  problem: { ...typography.label, color: colors.errorText },
  change: { ...typography.label, color: colors.saffronText },
  // A long amount or a large system font puts the button on its own line.
  bar: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", columnGap: spacing.md, rowGap: spacing.sm, paddingHorizontal: spacing.md, paddingVertical: 12, borderTopWidth: 1, borderTopColor: colors.border, backgroundColor: colors.white },
  total: { flexShrink: 0 },
  caption: { ...typography.caption, color: colors.textMuted },
  amount: { ...typography.priceTotal, color: colors.text },
  button: { flexGrow: 1, flexShrink: 1, flexBasis: 196 },
});
