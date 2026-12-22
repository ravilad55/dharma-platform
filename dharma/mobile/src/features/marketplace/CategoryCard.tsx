import React from "react";
import { Pressable, type StyleProp, StyleSheet, Text, View, type ViewStyle } from "react-native";

import type { ProductCategory } from "../../api/catalog";
import { borderRadius, colors, spacing, typography } from "../../design-system";
import { ProductImage } from "../samagri/ProductImage";
import { categoryPhoto } from "./marketplaceImages";

/** A small round-cornered photo with the name below, or, for the page of all categories, a large card. */
export function CategoryCard({ category, imageReference, onPress, large = false, style }: { large?: boolean; category: ProductCategory; imageReference?: string; onPress: () => void; style?: StyleProp<ViewStyle> }) {
  return (
    <Pressable testID={`category-${category.id}`} accessibilityRole="button" accessibilityLabel={category.name} onPress={onPress} style={({ pressed }) => [styles.card, large && styles.largeCard, style, pressed && styles.pressed]}>
      <View style={[styles.image, large && styles.largeImage]}>
        <ProductImage photo={categoryPhoto(category.name)} imageReference={imageReference} />
      </View>
      <Text style={[styles.name, large && styles.largeName]} numberOfLines={2}>{category.name}</Text>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  card: { width: 92, alignItems: "center" },
  pressed: { opacity: 0.8 },
  image: { width: "100%", aspectRatio: 1, borderRadius: borderRadius.md, overflow: "hidden", backgroundColor: colors.warmCreamLight },
  largeCard: { alignItems: "stretch", borderRadius: borderRadius.lg, borderWidth: 1, borderColor: colors.border, overflow: "hidden", backgroundColor: colors.white },
  largeImage: { aspectRatio: 1.25, borderRadius: 0 },
  largeName: { ...typography.bodyStrong, marginTop: 0, paddingHorizontal: spacing.sm, paddingVertical: 12 },
  name: { ...typography.label, color: colors.text, textAlign: "center", marginTop: spacing.sm },
});
