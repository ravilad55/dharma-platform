import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";

import type { FoodCartLine } from "../../api/foodCart";
import { colors, LineIcon, spacing, Stepper, typography } from "../../design-system";
import { formatMinor } from "../../utils/money";
import { MAX_QUANTITY } from "./AddToFoodCart";
import { choicesText, lineProblemText, priceChangeText } from "./cartText";

type Props = { line: FoodCartLine; currency: string; /** Without buttons, because an expired cart cannot be changed. */ readOnly: boolean; busy: boolean; onQuantity: (quantity: number) => void; onRemove: () => void };

export function FoodCartLineCard({ line, currency, readOnly, busy, onQuantity, onRemove }: Props) {
  const choices = choicesText(line);
  const priceChange = readOnly ? null : priceChangeText(line, currency);
  const name = choices ? `${line.name}, ${choices}` : line.name;
  return (
    <View style={styles.card} testID={`food-line-${line.id}`}>
      <View style={styles.top}>
        <View style={styles.texts}>
          <Text style={[styles.name, readOnly && styles.grey]}>{line.name}</Text>
          {choices ? <Text style={styles.small}>{choices}</Text> : null}
          {line.unitPriceMinor === null ? null : <Text style={styles.small}>{formatMinor(line.unitPriceMinor, currency)} each</Text>}
        </View>
        {readOnly ? null : (
          <Pressable accessibilityRole="button" accessibilityLabel={`Remove ${name}`} accessibilityState={{ disabled: busy }} disabled={busy} onPress={onRemove} style={[styles.remove, busy && styles.dimmed]}>
            <LineIcon name="trash" size={20} color={colors.textMuted} />
          </Pressable>
        )}
      </View>
      {line.problem && !readOnly ? <Text style={styles.problem}>{lineProblemText(line.problem)}</Text> : null}
      {priceChange ? <Text style={styles.change}>{priceChange}</Text> : null}
      <View style={styles.bottom}>
        {readOnly ? (
          <Text style={styles.small}>Quantity {line.quantity}</Text>
        ) : (
          <Stepper
            quantity={line.quantity}
            quantityLabel={`Quantity ${line.quantity}`}
            quantityTestID={`food-quantity-${line.id}`}
            lessLabel={`Decrease ${name}`}
            lessDisabled={busy || line.quantity <= 1}
            onLess={() => onQuantity(line.quantity - 1)}
            moreLabel={`Increase ${name}`}
            moreDisabled={busy || line.problem !== null || line.quantity >= MAX_QUANTITY}
            onMore={() => onQuantity(line.quantity + 1)}
          />
        )}
        <Text testID={`food-line-total-${line.id}`} style={[styles.total, readOnly && styles.grey]}>{line.lineTotalMinor === null ? "–" : formatMinor(line.lineTotalMinor, currency)}</Text>
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  card: { gap: spacing.xs, paddingVertical: spacing.md, borderBottomWidth: 1, borderColor: colors.border },
  top: { flexDirection: "row", alignItems: "flex-start", gap: spacing.sm },
  texts: { flex: 1, minWidth: 0, gap: 2 },
  name: { ...typography.bodyStrong, color: colors.text },
  small: { ...typography.small, color: colors.textMuted },
  grey: { color: colors.textMuted },
  remove: { width: 44, height: 44, marginTop: -11, marginRight: -11, alignItems: "center", justifyContent: "center" },
  dimmed: { opacity: 0.35 },
  problem: { ...typography.label, color: colors.errorText },
  change: { ...typography.label, color: colors.saffronText },
  bottom: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", justifyContent: "space-between", gap: spacing.sm, marginTop: spacing.xs },
  total: { ...typography.price, color: colors.text },
});
