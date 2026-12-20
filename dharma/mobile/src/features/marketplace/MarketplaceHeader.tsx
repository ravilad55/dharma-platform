import React from "react";
import { StyleSheet, Text, View } from "react-native";

import { colors, LineIcon, LocationSelector, NotificationButton, spacing } from "../../design-system";

type MarketplaceHeaderProps = {
  displayName?: string | null;
  location: string;
  locationDisabled?: boolean;
  onLocationPress: () => void;
  onNotificationPress: () => void;
};

export function MarketplaceHeader({ displayName, location, locationDisabled, onLocationPress, onNotificationPress }: MarketplaceHeaderProps) {
  return (
    <View style={styles.header}>
      <View style={styles.topRow}>
        <View style={styles.brand} accessible accessibilityRole="header" accessibilityLabel="Dharma">
          <LineIcon name="diya" size={26} color={colors.primary} filled />
          <Text style={styles.wordmark}>Dharma</Text>
        </View>
        <View style={styles.actions}>
          <LocationSelector location={location} disabled={locationDisabled} onPress={onLocationPress} style={styles.location} />
          <NotificationButton onPress={onNotificationPress} />
        </View>
      </View>
      <Text style={styles.greeting} numberOfLines={1}>Namaste, {displayName?.trim() || "Devotee"} 🙏</Text>
      <Text style={styles.subtitle}>Everything you need for your daily pooja.</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  header: { paddingHorizontal: spacing.md, paddingTop: spacing.sm, paddingBottom: 12 },
  topRow: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: spacing.sm },
  brand: { flexDirection: "row", alignItems: "center", gap: 6 },
  wordmark: { fontFamily: "Inter", fontSize: 22, fontWeight: "800", letterSpacing: 0.3, color: colors.primary },
  actions: { flex: 1, flexDirection: "row", alignItems: "center", justifyContent: "flex-end", gap: spacing.sm },
  location: { flexShrink: 1, minHeight: 44 },
  greeting: { fontFamily: "Inter", fontSize: 20, fontWeight: "700", color: colors.text, marginTop: 12 },
  subtitle: { fontFamily: "Inter", fontSize: 14, lineHeight: 20, color: colors.textMuted, marginTop: 2 },
});
