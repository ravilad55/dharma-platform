import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";

import { colors, LineIcon, spacing, typography } from "../../design-system";

/** Back and the title, with an optional second line. */
export function ScreenHeader({ title, subtitle, backLabel = "Go back", onBack }: { title: string; subtitle?: string; backLabel?: string; onBack: () => void }) {
  return (
    <View style={styles.header}>
      <Pressable accessibilityRole="button" accessibilityLabel={backLabel} onPress={onBack} style={styles.button}>
        <LineIcon name="chevron-left" size={24} />
      </Pressable>
      <View style={styles.titles}>
        <Text style={styles.title} accessibilityRole="header" numberOfLines={1}>{title}</Text>
        {subtitle ? <Text style={styles.subtitle} numberOfLines={1}>{subtitle}</Text> : null}
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  header: { minHeight: 56, flexDirection: "row", alignItems: "center", paddingHorizontal: spacing.md, backgroundColor: colors.white },
  button: { width: 44, minHeight: 44, justifyContent: "center" },
  titles: { flex: 1, minWidth: 0 },
  title: { ...typography.title, color: colors.text },
  subtitle: { ...typography.small, color: colors.textMuted },
});
