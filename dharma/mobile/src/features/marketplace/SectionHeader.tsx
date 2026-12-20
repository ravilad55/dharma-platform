import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";

import { colors, LineIcon, spacing } from "../../design-system";

export function SectionHeader({ title, onViewAll }: { title: string; onViewAll?: () => void }) {
  return (
    <View style={styles.row}>
      <Text style={styles.title} accessibilityRole="header">{title}</Text>
      {onViewAll ? (
        <Pressable accessibilityRole="button" accessibilityLabel={`View all, ${title}`} onPress={onViewAll} style={styles.viewAll}>
          <Text style={styles.viewAllText}>View All</Text>
          <LineIcon name="chevron-right" size={16} color={colors.primary} />
        </Pressable>
      ) : null}
    </View>
  );
}

const styles = StyleSheet.create({
  row: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", minHeight: 44, paddingHorizontal: spacing.md, marginBottom: spacing.xs },
  title: { flexShrink: 1, fontFamily: "Inter", fontSize: 18, fontWeight: "700", color: colors.text },
  viewAll: { minHeight: 44, paddingLeft: spacing.sm, flexDirection: "row", alignItems: "center" },
  viewAllText: { fontFamily: "Inter", fontSize: 13, fontWeight: "700", color: colors.primary },
});
