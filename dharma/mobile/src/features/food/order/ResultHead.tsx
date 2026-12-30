import React from "react";
import { StyleSheet, Text, View } from "react-native";

import { colors, LineIcon, type LineIconName, spacing, typography } from "../../../design-system";

const looks = { done: { icon: "check", ring: colors.greenLight, disc: colors.green }, waiting: { icon: "clock", ring: colors.saffronLight, disc: colors.saffronText }, over: { icon: "close", ring: colors.warmCreamDark, disc: colors.textMuted } } as const satisfies Record<string, { icon: LineIconName; ring: string; disc: string }>;

/** The result in a picture and in words. */
export function ResultHead({ look, title, text }: { look: keyof typeof looks; title: string; text: string }) {
  const { icon, ring, disc } = looks[look];
  return (
    <View style={styles.head} accessibilityLiveRegion="polite">
      <View style={[styles.ring, { backgroundColor: ring }]}>
        <View style={[styles.disc, { backgroundColor: disc }]}><LineIcon name={icon} size={36} color={colors.white} /></View>
      </View>
      <Text style={styles.title} accessibilityRole="header">{title}</Text>
      <Text style={styles.text}>{text}</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  head: { alignItems: "center", gap: spacing.sm, paddingVertical: spacing.lg },
  ring: { width: 92, height: 92, alignItems: "center", justifyContent: "center", borderRadius: 46 },
  disc: { width: 68, height: 68, alignItems: "center", justifyContent: "center", borderRadius: 34 },
  title: { ...typography.display, marginTop: spacing.sm, textAlign: "center", color: colors.text },
  text: { ...typography.body, textAlign: "center", color: colors.textMuted },
});
