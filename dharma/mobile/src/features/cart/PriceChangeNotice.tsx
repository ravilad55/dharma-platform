import React from "react";
import { StyleSheet, Text, View } from "react-native";

import type { CartItem } from "../../api/cart";
import { borderRadius, colors, DharmaButton, spacing, typography } from "../../design-system";
import { formatPrice } from "../../utils/money";
import type { CartChanges } from "./useCartChanges";

/** A product that cannot be ordered has to be removed, whatever it costs. */
export const needsPriceAcceptance = (item: CartItem) => item.priceChanged && item.available;

/**
 * A changed price of one cart line, and the only way to agree to it (doc 28-C §8.4). Every amount comes from the server.
 * The request names the price on the screen, so a price that changed once more is refused and shown again.
 */
export function PriceChangeNotice({ item, currency, changes, onAccepted }: { item: CartItem; currency: string; changes: CartChanges; onAccepted?: () => void }) {
  if (!needsPriceAcceptance(item)) return null;

  const more = item.unitPriceDifference > 0;
  const newPrice = formatPrice(item.currentUnitPrice, currency);
  return (
    <View style={styles.notice} testID={`price-change-${item.id}`} accessibilityRole="alert">
      <Text style={styles.title}>{more ? "The price of this product has gone up" : "The price of this product has gone down"}</Text>
      <Row label="Previous price" value={formatPrice(item.unitPrice, currency)} />
      <Row label="New price" value={newPrice} strong />
      <Row label={more ? "More per unit" : "Less per unit"} value={formatPrice(Math.abs(item.unitPriceDifference), currency)} />
      <Row label={`New total for ${item.quantity}`} value={formatPrice(item.currentSubtotal, currency)} strong />
      <DharmaButton
        title={`Accept ${newPrice}`}
        accessibilityLabel={`Accept the new price ${newPrice} for ${item.name}`}
        testID={`accept-price-${item.id}`}
        size="medium"
        style={styles.accept}
        loading={changes.acceptingItemId === item.id}
        disabled={changes.disabled && changes.acceptingItemId !== item.id}
        onPress={() => changes.acceptPrice(item, onAccepted)}
      />
      {changes.error?.priceOfItemId === item.id ? <Text style={styles.error}>{changes.error.message}</Text> : null}
    </View>
  );
}

function Row({ label, value, strong = false }: { label: string; value: string; strong?: boolean }) {
  return (
    <View style={styles.row}>
      <Text style={[styles.text, styles.label]}>{label}</Text>
      <Text style={[styles.text, strong && styles.strong]}>{value}</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  notice: { backgroundColor: colors.saffronLight, borderRadius: borderRadius.md, padding: 12, marginTop: 12, gap: spacing.xs },
  title: { ...typography.bodyStrong, color: colors.saffronText, marginBottom: spacing.xs },
  row: { flexDirection: "row", justifyContent: "space-between", gap: spacing.sm },
  text: { ...typography.body, color: colors.text },
  label: { flexShrink: 1 },
  strong: { fontWeight: "700" },
  accept: { marginTop: spacing.sm },
  error: { ...typography.label, color: colors.errorText, marginTop: spacing.xs },
});
