import React from "react";
import { Pressable, type StyleProp, StyleSheet, Text, View, type ViewStyle } from "react-native";

import type { FoodAmounts, FoodCollection, FoodFulfilment } from "../../../api/foodOrders";
import { borderRadius, colors, LineIcon, type LineIconName, spacing, typography } from "../../../design-system";
import { formatMinor } from "../../../utils/money";

export function Card({ children, testID, style }: { children: React.ReactNode; testID?: string; style?: StyleProp<ViewStyle> }) {
  return <View style={[styles.card, style]} testID={testID}>{children}</View>;
}

export function Section({ title, action, children }: { title: string; action?: React.ReactNode; children: React.ReactNode }) {
  return (
    <View style={styles.section}>
      <View style={styles.sectionHead}>
        <Text style={styles.sectionTitle} accessibilityRole="header">{title}</Text>
        {action}
      </View>
      {children}
    </View>
  );
}

export function TextLink({ title, label = title, onPress, disabled = false, testID }: { title: string; label?: string; onPress: () => void; disabled?: boolean; testID?: string }) {
  return (
    <Pressable testID={testID} accessibilityRole="button" accessibilityLabel={label} accessibilityState={{ disabled }} disabled={disabled} onPress={onPress} style={({ pressed }) => [styles.link, (pressed || disabled) && styles.dimmed]}>
      <Text style={styles.linkText}>{title}</Text>
    </Pressable>
  );
}

export function Row({ label, value, strong = false, testID }: { label: string; value: string; strong?: boolean; testID?: string }) {
  return (
    <View style={styles.row} accessible accessibilityLabel={`${label}, ${value}`} testID={testID}>
      <Text style={[styles.label, strong && styles.strong]}>{label}</Text>
      <Text style={[styles.value, strong && styles.strong]}>{value}</Text>
    </View>
  );
}

type ChoiceProps = { title: string; text: string; icon: LineIconName; selected: boolean; disabled?: boolean; onPress: () => void; testID: string };

/** One of a few possibilities. One that is not possible stays visible with the reason. */
export function Choice({ title, text, icon, selected, disabled = false, onPress, testID }: ChoiceProps) {
  return (
    <Pressable
      testID={testID}
      accessibilityRole="radio"
      accessibilityLabel={`${title}, ${text}`}
      accessibilityState={{ selected, checked: selected, disabled }}
      aria-checked={selected}
      disabled={disabled}
      onPress={onPress}
      style={[styles.choice, selected && styles.choiceSelected, disabled && styles.choiceDisabled]}
    >
      <View style={[styles.radio, selected && styles.radioSelected]}>{selected ? <View style={styles.radioDot} /> : null}</View>
      <View style={styles.choiceTexts}>
        <Text style={[styles.choiceTitle, disabled && styles.muted]}>{title}</Text>
        <Text style={styles.choiceText}>{text}</Text>
      </View>
      <LineIcon name={icon} size={22} color={disabled ? colors.textMuted : colors.primary} />
    </Pressable>
  );
}

type LineProps = { name: string; choices: string; quantity: number; unitPriceMinor: number | null; lineTotalMinor: number | null; currency: string; first: boolean; testID?: string; children?: React.ReactNode };

export function DishLine({ name, choices, quantity, unitPriceMinor, lineTotalMinor, currency, first, testID, children }: LineProps) {
  return (
    <View style={!first && styles.lineBorder} testID={testID}>
      <Text style={styles.dish}>{name}</Text>
      {choices ? <Text style={styles.small}>{choices}</Text> : null}
      <View style={styles.row}>
        <Text style={styles.small}>{unitPriceMinor === null ? `Qty ${quantity}` : `Qty ${quantity} × ${formatMinor(unitPriceMinor, currency)}`}</Text>
        {lineTotalMinor === null ? null : <Text style={styles.price}>{formatMinor(lineTotalMinor, currency)}</Text>}
      </View>
      {children}
    </View>
  );
}

/** Exactly as the server has calculated them. Nothing is added up here. */
export function AmountsCard({ amounts, fulfilment, totalMinor, totalLabel }: { amounts: FoodAmounts; fulfilment: FoodFulfilment; totalMinor: number | null; totalLabel: string }) {
  const { currency, itemsMinor, deliveryFeeMinor, taxes } = amounts;
  return (
    <Card testID="food-amounts">
      <Row label="Dishes" value={formatMinor(itemsMinor, currency)} testID="amount-dishes" />
      {fulfilment === "delivery" ? <Row label="Delivery fee" value={deliveryFeeMinor === 0 ? "Free" : formatMinor(deliveryFeeMinor, currency)} testID="amount-fee" /> : null}
      {taxes.components.map((tax) => <Row key={tax.name} label={tax.isIncluded ? `${tax.name} (included)` : tax.name} value={formatMinor(tax.amountMinor, currency)} />)}
      {totalMinor === null ? null : (
        <>
          <View style={styles.divider} />
          <Row label={totalLabel} value={formatMinor(totalMinor, currency)} strong testID="amount-total" />
        </>
      )}
      {taxes.mode === "included_in_prices" ? <Text style={styles.small}>Prices include taxes.</Text> : null}
    </Card>
  );
}

/** Where to collect. The street of a cloud kitchen is never shown. */
export function CollectionText({ outlet, collection }: { outlet: { name: string; kind: string | null }; collection: FoodCollection | null }) {
  const address = collection?.address;
  const instructions = collection?.instructions?.trim();
  return (
    <>
      <Text style={styles.dish}>{outlet.name}</Text>
      {address ? <Text style={styles.body}>{[address.line1, address.line2, address.postalCode].filter(Boolean).join(", ")}</Text> : null}
      {instructions ? <Text style={styles.body}>{instructions}</Text> : null}
      {!address && outlet.kind === "cloud_kitchen" ? <Text style={styles.small}>{instructions ? "The app does not show the street of a cloud kitchen." : "The app does not show the street of a cloud kitchen, and this kitchen has not said yet where to collect."}</Text> : null}
    </>
  );
}

const styles = StyleSheet.create({
  card: { padding: spacing.md, borderRadius: borderRadius.lg, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.white },
  section: { gap: spacing.sm },
  sectionHead: { minHeight: 44, flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: spacing.sm },
  sectionTitle: { ...typography.heading, flexShrink: 1, color: colors.text },
  link: { minHeight: 44, justifyContent: "center" },
  linkText: { ...typography.buttonSmall, color: colors.primary },
  dimmed: { opacity: 0.5 },
  row: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", justifyContent: "space-between", columnGap: spacing.sm, paddingVertical: spacing.xs },
  label: { ...typography.body, flexShrink: 1, color: colors.textMuted },
  value: { ...typography.label, flexShrink: 1, color: colors.text },
  strong: { ...typography.price, color: colors.text },
  divider: { height: 1, marginVertical: spacing.sm, backgroundColor: colors.border },
  choice: { minHeight: 72, flexDirection: "row", alignItems: "center", gap: 12, padding: spacing.md, borderRadius: borderRadius.lg, borderWidth: 1.5, borderColor: colors.border, backgroundColor: colors.white },
  choiceSelected: { borderColor: colors.primary, backgroundColor: colors.primaryLight },
  choiceDisabled: { backgroundColor: colors.warmCreamLight },
  choiceTexts: { flex: 1, minWidth: 0 },
  choiceTitle: { ...typography.bodyStrong, color: colors.text },
  choiceText: { ...typography.small, color: colors.textOnSoft },
  muted: { color: colors.textOnSoft },
  radio: { width: 22, height: 22, alignItems: "center", justifyContent: "center", borderRadius: 11, borderWidth: 1.5, borderColor: colors.controlBorder },
  radioSelected: { borderColor: colors.primary },
  radioDot: { width: 12, height: 12, borderRadius: 6, backgroundColor: colors.primary },
  lineBorder: { marginTop: 12, paddingTop: 12, borderTopWidth: 1, borderTopColor: colors.border },
  dish: { ...typography.bodyStrong, color: colors.text },
  body: { ...typography.body, color: colors.text },
  small: { ...typography.small, color: colors.textMuted },
  price: { ...typography.price, color: colors.text },
});
