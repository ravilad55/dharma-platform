import React from "react";
import { StyleSheet, Text, View } from "react-native";
import { useMutation, useQueryClient } from "@tanstack/react-query";

import { acceptCartItemPrice, type Cart, type CartItem } from "../../api/cart";
import { borderRadius, colors, DharmaButton, spacing } from "../../design-system";
import { formatMoney } from "../../utils/money";
import { getCartChangeErrorMessage, isCartOutdated } from "./cartErrors";

/**
 * A changed price of one cart line, and the only way to agree to it (doc 28-C §8.4). Every amount comes from the server.
 * The request names the price on the screen, so a price that changed once more is refused and shown again.
 */
export function PriceChangeNotice({ item, currency, disabled, onAccepted }: { item: CartItem; currency: string; disabled: boolean; onAccepted?: () => void }) {
  const queryClient = useQueryClient();
  const acceptance = useMutation({
    mutationFn: (unitPrice: number) => acceptCartItemPrice(item.id, unitPrice),
    onSuccess: (cart: Cart) => {
      queryClient.setQueryData(["cart"], cart);
      onAccepted?.();
    },
    onError: (error) => {
      if (isCartOutdated(error)) void queryClient.invalidateQueries({ queryKey: ["cart"] });
    },
  });
  // A product that cannot be ordered has to be removed, whatever it costs.
  if (!item.priceChanged || !item.available) return null;

  const more = item.unitPriceDifference > 0;
  const newPrice = formatMoney(item.currentUnitPrice, currency);
  return (
    <View style={styles.notice} testID={`price-change-${item.id}`} accessibilityRole="alert">
      <Text style={styles.title}>The price of this product has changed</Text>
      <Row label="Previous price" value={formatMoney(item.unitPrice, currency)} />
      <Row label="New price" value={newPrice} strong />
      <Row label={more ? "More per unit" : "Less per unit"} value={formatMoney(Math.abs(item.unitPriceDifference), currency)} />
      <Row label={`New total for ${item.quantity}`} value={formatMoney(item.currentSubtotal, currency)} strong />
      <DharmaButton
        title={`Accept ${newPrice}`}
        accessibilityLabel={`Accept the new price ${newPrice} for ${item.name}`}
        testID={`accept-price-${item.id}`}
        variant="outline"
        size="medium"
        loading={acceptance.isPending}
        disabled={disabled || acceptance.isPending}
        onPress={() => acceptance.mutate(item.currentUnitPrice)}
      />
      {acceptance.isError ? <Text style={styles.error}>{getCartChangeErrorMessage(acceptance.error)}</Text> : null}
    </View>
  );
}

function Row({ label, value, strong = false }: { label: string; value: string; strong?: boolean }) {
  return (
    <View style={styles.row}>
      <Text style={styles.text}>{label}</Text>
      <Text style={[styles.text, strong && styles.strong]}>{value}</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  notice: { backgroundColor: colors.saffronLight, borderRadius: borderRadius.md, padding: spacing.sm, marginTop: spacing.sm, gap: spacing.xs },
  title: { color: colors.text, fontSize: 14, fontWeight: "800" },
  row: { flexDirection: "row", justifyContent: "space-between", gap: spacing.sm },
  text: { color: colors.text, fontSize: 14 },
  strong: { fontWeight: "800" },
  error: { color: colors.error, fontSize: 13, fontWeight: "700" },
});
