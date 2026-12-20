import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";

import { colors, spacing } from "../../design-system";

/** Back and a centred title, with an optional second line. */
export function ScreenHeader({ title, subtitle, backLabel = "Go back", onBack }: { title: string; subtitle?: string; backLabel?: string; onBack: () => void }) {
  return (
    <View style={styles.header}>
      <Pressable accessibilityRole="button" accessibilityLabel={backLabel} onPress={onBack} style={styles.button}>
        <Text style={styles.back} maxFontSizeMultiplier={1.2}>‹</Text>
      </Pressable>
      <View style={styles.titles}>
        <Text style={styles.title} accessibilityRole="header" numberOfLines={1}>{title}</Text>
        {subtitle ? <Text style={styles.subtitle} numberOfLines={1}>{subtitle}</Text> : null}
      </View>
      <View style={styles.button} />
    </View>
  );
}

const styles = StyleSheet.create({
  header: { minHeight: 60, flexDirection: "row", alignItems: "center", paddingHorizontal: spacing.md, backgroundColor: colors.white },
  button: { width: 44, minHeight: 44, justifyContent: "center" },
  back: { color: colors.text, fontSize: 40, fontWeight: "300", lineHeight: 42 },
  titles: { flex: 1, minWidth: 0, alignItems: "center" },
  title: { fontFamily: "Inter", color: colors.text, fontSize: 20, fontWeight: "800" },
  subtitle: { fontFamily: "Inter", color: colors.textMuted, fontSize: 13 },
});
