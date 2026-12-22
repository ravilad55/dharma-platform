import React from "react";
import { type StyleProp, StyleSheet, Text, View, type ViewStyle } from "react-native";

import { LineIcon, type LineIconName } from "./LineIcon";
import { borderRadius, colors, spacing } from "./tokens";
import { typography } from "./typography";

export type NoticeTone = "error" | "warning" | "success";

const tones: Record<NoticeTone, { icon: LineIconName; text: string; background: string }> = {
  error: { icon: "alert", text: colors.errorText, background: colors.errorLight },
  warning: { icon: "alert", text: colors.saffronText, background: colors.saffronLight },
  success: { icon: "check", text: colors.greenText, background: colors.greenLight },
};

/** A message about what the customer just did or has to do. The icon and the words say it, not only the colour. */
export function Notice({ tone, message, children, testID, style }: { tone: NoticeTone; message: string; children?: React.ReactNode; testID?: string; style?: StyleProp<ViewStyle> }) {
  const { icon, text, background } = tones[tone];
  return (
    <View testID={testID} style={[styles.notice, { backgroundColor: background }, style]}>
      <LineIcon name={icon} size={20} color={text} style={styles.icon} />
      <Text style={[styles.text, { color: text }]} accessibilityRole="alert" accessibilityLiveRegion="polite">{message}</Text>
      {children}
    </View>
  );
}

const styles = StyleSheet.create({
  notice: { flexDirection: "row", alignItems: "center", gap: spacing.sm, minHeight: 44, paddingHorizontal: 12, borderRadius: borderRadius.md },
  icon: { alignSelf: "flex-start", marginTop: 12 },
  text: { ...typography.label, flex: 1, paddingVertical: 12 },
});
