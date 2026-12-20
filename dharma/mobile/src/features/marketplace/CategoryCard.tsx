import React from "react";
import { Pressable, type StyleProp, StyleSheet, Text, View, type ViewStyle } from "react-native";

import type { ProductCategory } from "../../api/catalog";
import { borderRadius, colors, spacing } from "../../design-system";
import { ProductImage } from "../samagri/ProductImage";
import { categoryPhoto } from "./marketplaceImages";

export function CategoryCard({ category, imageReference, onPress, style }: { category: ProductCategory; imageReference?: string; onPress: () => void; style?: StyleProp<ViewStyle> }) {
  return (
    <Pressable testID={`category-${category.id}`} accessibilityRole="button" accessibilityLabel={category.name} onPress={onPress} style={({ pressed }) => [styles.card, style, pressed && styles.pressed]}>
      <View style={styles.image}>
        <ProductImage photo={categoryPhoto(category.name)} imageReference={imageReference} />
      </View>
      <Text style={styles.name} numberOfLines={2}>{category.name}</Text>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  card: { width: 92, alignItems: "center" },
  pressed: { opacity: 0.8 },
  image: { width: "100%", aspectRatio: 1, borderRadius: borderRadius.lg, overflow: "hidden", borderWidth: 1, borderColor: colors.border, backgroundColor: colors.warmCreamLight },
  name: { fontFamily: "Inter", fontSize: 13, lineHeight: 17, fontWeight: "600", color: colors.text, textAlign: "center", marginTop: spacing.sm },
});
