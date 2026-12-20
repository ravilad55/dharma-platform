import React, { useState } from "react";
import { StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";

import { borderRadius, colors, DharmaButton, spacing } from "../../design-system";
import { useCheckout } from "./checkoutStore";

/** Shown while it is not known whether an order was placed. Explains why the cart cannot be changed and leads back to it. */
export function PendingOrderNotice({ onReviewScreen = false, onGiveUp }: { onReviewScreen?: boolean; onGiveUp?: () => void }) {
  const [asking, setAsking] = useState(false);
  const { attempt, submitting, restoreFailed, retryRestore } = useCheckout();

  if (restoreFailed) {
    return (
      <View style={styles.notice} testID="checkout-restore-failed">
        <Text style={styles.title}>We couldn&apos;t check for an unfinished order</Text>
        <Text style={styles.text}>Your cart stays as it is until this works.</Text>
        <DharmaButton title="Check Again" variant="outline" size="medium" onPress={() => void retryRestore()} />
      </View>
    );
  }
  if (submitting && !onReviewScreen) {
    return (
      <View style={styles.notice} testID="checkout-submitting">
        <Text style={styles.title}>Placing your order…</Text>
      </View>
    );
  }
  if (!attempt || submitting) return null;
  return (
    <View style={styles.notice} testID="pending-order-notice" accessibilityRole="alert">
      <Text style={styles.title}>Your order is not confirmed yet</Text>
      <Text style={styles.text}>
        We don&apos;t know whether your last order was placed. Try again to finish it. This never creates a second order. Until then your cart and address stay as they are.
      </Text>
      {onGiveUp && !asking ? <DharmaButton title="Cancel This Order" testID="give-up-order" variant="outline" size="medium" onPress={() => setAsking(true)} /> : null}
      {onGiveUp && asking ? (
        <>
          <Text style={styles.text}>If your order was placed, it will be cancelled and your cart will be empty.</Text>
          <DharmaButton title="Yes, Cancel Order" testID="give-up-confirm" variant="outline" size="medium" onPress={() => { setAsking(false); onGiveUp(); }} />
          <DharmaButton title="Keep Order" testID="give-up-keep" variant="outline" size="medium" onPress={() => setAsking(false)} />
        </>
      ) : null}
      {onReviewScreen ? null : (
        <DharmaButton title="Finish Order" testID="finish-order" variant="outline" size="medium" onPress={() => router.push("/(protected)/order-review")} />
      )}
    </View>
  );
}

const styles = StyleSheet.create({
  notice: { backgroundColor: colors.saffronLight, borderRadius: borderRadius.md, padding: spacing.md, marginVertical: spacing.sm, gap: spacing.sm },
  title: { fontFamily: "Inter", color: colors.text, fontSize: 16, fontWeight: "800" },
  text: { fontFamily: "Inter", color: colors.text, fontSize: 14, lineHeight: 20 },
});
