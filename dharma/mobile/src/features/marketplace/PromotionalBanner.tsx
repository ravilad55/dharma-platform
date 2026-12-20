import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";

import { borderRadius, colors, spacing } from "../../design-system";
import { ProductImage } from "../samagri/ProductImage";
import { bannerPhoto } from "./marketplaceImages";

/** The whole banner is one button. The artwork is bundled, so it is there without a network. */
export function PromotionalBanner({ onPress }: { onPress: () => void }) {
  return (
    <Pressable testID="promo-banner" accessibilityRole="button" accessibilityLabel="Bring Divinity to Your Home. Shop Now" onPress={onPress} style={({ pressed }) => [styles.banner, pressed && styles.pressed]}>
      <View style={styles.text}>
        <Text style={styles.title}>Bring Divinity to Your Home</Text>
        <Text style={styles.subtitle}>Discover everything you need for your daily pooja.</Text>
        <View style={styles.cta}>
          <Text style={styles.ctaText}>Shop Now</Text>
        </View>
      </View>
      <View style={styles.art}>
        <ProductImage photo={bannerPhoto} imageReference="catalog/brass-diya-set.png" />
      </View>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  banner: { justifyContent: "center", marginHorizontal: spacing.md, minHeight: 176, borderRadius: borderRadius.lg, overflow: "hidden", backgroundColor: colors.primary },
  pressed: { opacity: 0.92 },
  // The text decides the height, also with a large system font; the artwork fills the rest of the width.
  text: { width: "62%", padding: spacing.md },
  title: { fontFamily: "Inter", fontSize: 21, lineHeight: 26, fontWeight: "800", color: colors.white },
  subtitle: { fontFamily: "Inter", fontSize: 13, lineHeight: 18, color: colors.white, marginTop: 6 },
  cta: { alignSelf: "flex-start", marginTop: 14, minHeight: 44, justifyContent: "center", paddingHorizontal: 18, borderRadius: borderRadius.full, backgroundColor: colors.white },
  ctaText: { fontFamily: "Inter", fontSize: 14, fontWeight: "700", color: colors.primary },
  art: { position: "absolute", top: 0, bottom: 0, right: 0, width: "38%", maxWidth: 220, borderTopLeftRadius: 88, borderBottomLeftRadius: 88, overflow: "hidden" },
});
