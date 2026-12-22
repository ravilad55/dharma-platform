import React from "react";
import { StyleSheet, Text, View } from "react-native";

import { colors, spacing, typography } from "../../design-system";
import { formatPrice } from "../../utils/money";

/** The bar at the bottom of the cart and the checkout: messages, the server's total and the next step. Without a total the button has the whole width. */
export function TotalBar({ total, currency, messages, children }: { total: number | null; currency: string; messages?: React.ReactNode; children: React.ReactNode }) {
  return (
    <View style={styles.bar} testID="total-bar">
      {messages}
      <View style={styles.row}>
        {total === null ? null : (
          <View style={styles.total} accessible accessibilityLabel={`Total ${formatPrice(total, currency)}`}>
            <Text style={styles.caption}>Total</Text>
            <Text style={styles.amount} testID="bar-total">{formatPrice(total, currency)}</Text>
          </View>
        )}
        <View style={styles.button}>{children}</View>
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  bar: { gap: spacing.sm, paddingHorizontal: spacing.md, paddingVertical: 12, borderTopWidth: 1, borderTopColor: colors.border, backgroundColor: colors.white },
  // A long amount or a large system font puts the button on its own line.
  row: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", columnGap: spacing.md, rowGap: spacing.sm },
  total: { flexShrink: 0 },
  caption: { ...typography.caption, color: colors.textMuted },
  amount: { ...typography.priceTotal, color: colors.text },
  button: { flexGrow: 1, flexShrink: 1, flexBasis: 196 },
});
