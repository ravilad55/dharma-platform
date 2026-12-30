import React, { useState } from "react";
import { Pressable, RefreshControl, ScrollView, StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";

import { clearFoodCart, type FoodCart, removeFoodCartItem, setFoodCartQuantity } from "../../../src/api/foodCart";
import { colors, ConfirmDialog, DharmaButton, EmptyState, ErrorState, LineIcon, Notice, Skeleton, spacing, typography } from "../../../src/design-system";
import { itemsText, outletProblemText, refusalText } from "../../../src/features/food/cartText";
import { FoodCartLineCard } from "../../../src/features/food/FoodCartLineCard";
import { NotUpToDate } from "../../../src/features/food/FoodParts";
import { foodCheckoutRoute, outletRoute } from "../../../src/features/food/foodRoutes";
import { problemOf, problemText, useKeepFresh } from "../../../src/features/food/useFood";
import { foodCartKey, useFoodCart, useFoodCartChange } from "../../../src/features/food/useFoodCart";
import { ScreenHeader } from "../../../src/features/marketplace/ScreenHeader";
import { formatMinor } from "../../../src/utils/money";

const toList = () => router.dismissTo("/(protected)/food");
const goBack = () => (router.canGoBack() ? router.back() : router.replace("/(protected)/food"));

/** The food cart. The cart of Pooja Samagri has its own tab and is not touched here. */
export default function FoodCartScreen() {
  // The bar on the screen before may have loaded the cart a moment ago; prices and availability must be those of now.
  const query = useFoodCart({ askWhenOpened: true });
  useKeepFresh(foodCartKey);
  const cart = query.data;
  const problem = problemOf(query.error);
  const message = problemText[problem && problem !== "missing" ? problem : "failed"];
  const retry = () => void query.refetch();
  return (
    <SafeAreaView style={styles.safeArea}>
      <ScreenHeader title="Food Cart" subtitle={cart?.outlet ? `${cart.outlet.name} · ${itemsText(cart.itemCount)}` : undefined} onBack={goBack} />
      {!cart ? (
        query.isError ? <ErrorState testID="food-cart-error" title="Your food cart could not be loaded" message={message} onRetry={retry} style={styles.fill} /> : <Loading />
      ) : cart.status === "empty" ? (
        <EmptyState testID="food-cart-empty" title="Your food cart is empty" message="Dishes that you add appear here. They are kept for 30 minutes after your last change." icon={<LineIcon name="bowl" color={colors.primary} />} actionLabel="Find Food" onAction={toList} style={styles.fill} />
      ) : (
        <Content cart={cart} notice={query.isRefetchError ? <NotUpToDate message={message} onRetry={retry} /> : null} onRefresh={query.refetch} />
      )}
    </SafeAreaView>
  );
}

function Content({ cart, notice, onRefresh }: { cart: FoodCart; notice: React.ReactNode; onRefresh: () => Promise<unknown> }) {
  const change = useFoodCartChange();
  const [asksToEmpty, setAsksToEmpty] = useState(false);
  const [refreshing, setRefreshing] = useState(false);
  const expired = cart.status === "expired";
  const outletProblem = expired ? null : outletProblemText(cart);
  const hasProblem = cart.items.some((line) => line.problem !== null);
  const refresh = async () => {
    setRefreshing(true);
    await onRefresh();
    setRefreshing(false);
  };
  const empty = (then?: () => void) => change.mutate(clearFoodCart, { onSuccess: then, onSettled: () => setAsksToEmpty(false) });

  return (
    <ScrollView testID="food-cart" style={styles.fill} contentContainerStyle={styles.content} showsVerticalScrollIndicator={false} refreshControl={<RefreshControl refreshing={refreshing} onRefresh={() => void refresh()} colors={[colors.primary]} tintColor={colors.primary} />}>
      {notice}
      {change.isError ? <Notice testID="food-cart-refusal" tone="error" message={refusalText(change.error)} /> : null}
      {expired ? <Notice testID="food-cart-expired" tone="warning" message="This cart has expired, because nothing was changed for 30 minutes. Its dishes can no longer be ordered." /> : null}
      {outletProblem ? <Notice testID="food-cart-outlet" tone="warning" message={outletProblem} /> : null}
      <View>
        {cart.items.map((line) => (
          <FoodCartLineCard key={line.id} line={line} currency={cart.currency} readOnly={expired} busy={change.isPending} onQuantity={(quantity) => change.mutate(() => setFoodCartQuantity(line.id, quantity))} onRemove={() => change.mutate(() => removeFoodCartItem(line.id))} />
        ))}
      </View>
      {expired ? (
        <DharmaButton testID="new-food-cart" title="Empty Cart and Start Again" loading={change.isPending} onPress={() => empty(toList)} />
      ) : (
        <>
          <View style={styles.links}>
            {cart.outlet?.isListed ? <Link testID="more-dishes" title="Add More Dishes" onPress={() => router.dismissTo(outletRoute(cart.outlet!.id))} /> : null}
            <Link testID="empty-food-cart" title="Empty Cart" disabled={change.isPending} onPress={() => setAsksToEmpty(true)} />
          </View>
          <View style={styles.sum}>
            <View style={styles.sumRow}>
              <Text style={styles.sumLabel}>Subtotal</Text>
              <Text testID="food-subtotal" style={styles.sumPrice}>{formatMinor(cart.subtotalMinor, cart.currency)}</Text>
            </View>
            {hasProblem ? <Text style={styles.sumText}>Without the dishes that cannot be ordered.</Text> : null}
            <Text style={styles.sumText}>Without the delivery fee. The cart is kept for 30 minutes after your last change.</Text>
          </View>
          <DharmaButton testID="food-to-checkout" title="Go to Checkout" disabled={!cart.isReady || outletProblem !== null || change.isPending} onPress={() => router.push(foodCheckoutRoute)} />
          {hasProblem ? <Text style={styles.sumText}>Please remove the dishes that cannot be ordered first.</Text> : null}
        </>
      )}
      <ConfirmDialog visible={asksToEmpty} testID="empty-dialog" title="Empty your food cart?" message={`${itemsText(cart.itemCount)} will be removed. Your Pooja Samagri cart stays as it is.`} confirmLabel="Empty Cart" cancelLabel="Keep My Cart" confirmTestID="empty-yes" cancelTestID="empty-no" busy={change.isPending} onConfirm={() => empty()} onCancel={() => setAsksToEmpty(false)} />
    </ScrollView>
  );
}

function Link({ title, onPress, disabled = false, testID }: { title: string; onPress: () => void; disabled?: boolean; testID: string }) {
  return (
    <Pressable testID={testID} accessibilityRole="button" accessibilityLabel={title} accessibilityState={{ disabled }} disabled={disabled} onPress={onPress} style={({ pressed }) => [styles.link, (pressed || disabled) && styles.dimmed]}>
      <Text style={styles.linkText}>{title}</Text>
    </Pressable>
  );
}

function Loading() {
  return (
    <View testID="food-cart-loading" style={styles.content}>
      <Skeleton height={96} accessibilityLabel="Loading food cart" />
      <Skeleton height={96} />
      <Skeleton width="50%" height={28} />
    </View>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  fill: { flex: 1 },
  content: { gap: spacing.md, paddingHorizontal: spacing.md, paddingBottom: spacing.xl },
  links: { flexDirection: "row", flexWrap: "wrap", justifyContent: "space-between", gap: spacing.sm },
  link: { minHeight: 44, justifyContent: "center" },
  linkText: { ...typography.buttonSmall, color: colors.primary },
  dimmed: { opacity: 0.4 },
  sum: { gap: spacing.xs, padding: spacing.md, borderRadius: 12, backgroundColor: colors.primaryLight },
  sumRow: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: spacing.md },
  sumLabel: { ...typography.bodyStrong, color: colors.text },
  sumPrice: { ...typography.priceTotal, color: colors.primary },
  sumText: { ...typography.small, color: colors.textOnSoft },
});
