import React from "react";
import { StyleSheet, Text, View } from "react-native";

import { colors, DefaultBadge, LineIcon, spacing, typography } from "../../design-system";
import { type AddressLinesSource, buildAddressLines } from "../orders/addressFormat";

/** The label of a saved address, and whether it is the default one. */
export function AddressTitle({ label, isDefault }: { label: string; isDefault: boolean }) {
  return (
    <View style={styles.titleRow}>
      <LineIcon name="pin" size={20} color={colors.primary} />
      <Text style={styles.label} accessibilityRole="header" numberOfLines={2}>{label}</Text>
      {isDefault ? <DefaultBadge /> : null}
    </View>
  );
}

/** Name, place and phone: the same few lines for a saved address and for the copy that an order keeps. */
export function AddressText({ address }: { address: AddressLinesSource }) {
  const [name, ...lines] = buildAddressLines(address);
  return (
    <View>
      <Text style={styles.name}>{name}</Text>
      {lines.map((line, index) => <Text key={index} style={styles.line}>{line}</Text>)}
    </View>
  );
}

const styles = StyleSheet.create({
  titleRow: { flexShrink: 1, flexDirection: "row", alignItems: "center", gap: spacing.sm },
  label: { ...typography.bodyStrong, flexShrink: 1, color: colors.text },
  name: { ...typography.bodyStrong, color: colors.text },
  line: { ...typography.body, color: colors.textOnSoft },
});
