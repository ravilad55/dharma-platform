import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";
import Svg, { Defs, LinearGradient, Rect, Stop } from "react-native-svg";

import { borderRadius, colors, decorative, spacing, typography } from "../../design-system";
import { ProductImage } from "../samagri/ProductImage";
import { bannerPhoto } from "./marketplaceImages";

/**
 * The whole banner is one button. The photo is bundled, so it is there without a network. The text always stands on plain burgundy: the
 * photo begins to show only to the right of it.
 */
export function PromotionalBanner({ onPress }: { onPress: () => void }) {
  return (
    <Pressable testID="promo-banner" accessibilityRole="button" accessibilityLabel="Bring Divinity to Your Home. Everything you need for your daily pooja. Shop Now" onPress={onPress} style={({ pressed }) => [styles.banner, pressed && styles.pressed]}>
      <View style={styles.photo}>
        <ProductImage photo={bannerPhoto} />
        <Svg style={styles.fade} width="100%" height="100%" {...decorative}>
          <Defs>
            <LinearGradient id="banner-fade" x1="0" y1="0" x2="1" y2="0">
              <Stop offset="0" stopColor={colors.primary} stopOpacity={1} />
              <Stop offset="0.2" stopColor={colors.primary} stopOpacity={1} />
              <Stop offset="0.65" stopColor={colors.primary} stopOpacity={0} />
            </LinearGradient>
          </Defs>
          <Rect x="0" y="0" width="100%" height="100%" fill="url(#banner-fade)" />
        </Svg>
      </View>
      <View style={styles.text}>
        <View style={styles.rule} />
        <Text style={styles.title}>Bring Divinity to Your Home</Text>
        <Text style={styles.subtitle}>Everything you need for your daily pooja.</Text>
        <View style={styles.cta}>
          <Text style={styles.ctaText}>Shop Now</Text>
        </View>
      </View>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  banner: { justifyContent: "center", marginHorizontal: spacing.md, minHeight: 188, borderRadius: borderRadius.lg, overflow: "hidden", backgroundColor: colors.primary },
  pressed: { opacity: 0.92 },
  // The photo starts at 42 % and is hidden until 53 %, where the text ends.
  photo: { position: "absolute", top: 0, bottom: 0, right: 0, width: "58%" },
  fade: { position: "absolute", top: 0, right: 0, bottom: 0, left: 0 },
  // The text decides the height, also with a large system font.
  text: { width: "53%", paddingLeft: spacing.md, paddingVertical: spacing.md },
  rule: { width: 28, height: 3, borderRadius: 2, marginBottom: 10, backgroundColor: colors.saffron },
  title: { ...typography.title, color: colors.white },
  subtitle: { ...typography.small, color: colors.white, marginTop: spacing.xs },
  cta: { alignSelf: "flex-start", marginTop: 12, minHeight: 44, justifyContent: "center", paddingHorizontal: 14, borderRadius: borderRadius.md, backgroundColor: colors.white },
  ctaText: { ...typography.buttonSmall, color: colors.primary },
});
