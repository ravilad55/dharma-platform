import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";

import { colors, DharmaLogo, LineIcon, spacing, typography } from "../../design-system";

type MarketplaceHeaderProps = {
  location: string;
  locationDisabled?: boolean;
  onLocationPress: () => void;
};

/** Where the order goes, and the name of the shop. */
export function MarketplaceHeader({ location, locationDisabled = false, onLocationPress }: MarketplaceHeaderProps) {
  return (
    <View style={styles.header}>
      <Pressable
        accessibilityRole="button"
        accessibilityLabel={locationDisabled ? `Current location: ${location}` : `Current location: ${location}. Tap to change location.`}
        accessibilityState={{ disabled: locationDisabled }}
        disabled={locationDisabled}
        onPress={onLocationPress}
        style={({ pressed }) => [styles.location, pressed && styles.pressed]}
      >
        <LineIcon name="pin" size={24} color={colors.primary} />
        <View style={styles.locationText}>
          <Text style={styles.caption}>Deliver to</Text>
          <Text style={styles.place} numberOfLines={1}>{location}</Text>
        </View>
        {locationDisabled ? null : <LineIcon name="chevron-down" size={16} color={colors.textMuted} />}
      </Pressable>
      <DharmaLogo size="small" layout="row" />
    </View>
  );
}

const styles = StyleSheet.create({
  header: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: spacing.md, paddingHorizontal: spacing.md, paddingTop: spacing.xs, paddingBottom: spacing.sm },
  location: { flexShrink: 1, minHeight: 48, flexDirection: "row", alignItems: "center", gap: spacing.sm },
  locationText: { flexShrink: 1 },
  pressed: { opacity: 0.7 },
  caption: { ...typography.caption, color: colors.textMuted },
  place: { ...typography.bodyStrong, color: colors.text },
});
