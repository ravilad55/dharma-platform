import React from "react";
import { StyleSheet, Text } from "react-native";

import { borderRadius, colors, spacing } from "./tokens";
import { typography } from "./typography";

/** Marks the default address. */
export const DefaultBadge = () => <Text style={styles.badge}>Default</Text>;

const styles = StyleSheet.create({
  badge: { ...typography.caption, flexShrink: 0, color: colors.saffronText, backgroundColor: colors.saffronLight, borderRadius: borderRadius.full, overflow: "hidden", paddingHorizontal: spacing.sm, paddingVertical: 2 },
});
