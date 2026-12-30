import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";

import type { FoodDish } from "../../api/food";
import { borderRadius, colors, spacing, typography } from "../../design-system";
import { FoodImage } from "./FoodImage";
import { SoldOutLabel, VegetarianMark } from "./FoodParts";
import { dishPriceText } from "./foodText";

/** A sold-out dish stays at its place, grey and labelled, and can still be opened. */
export function DishRow({ dish, currency, loadedAt, onPress }: { dish: FoodDish; currency: string; loadedAt: number; onPress: () => void }) {
  const price = dishPriceText(dish, currency);
  const sizes = dish.sizes.map((size) => (size.isSoldOut ? `${size.name} (sold out)` : size.name)).join(", ");
  const label = [dish.name, dish.dietaryMark === "vegetarian" ? "vegetarian according to the restaurant" : null, price, dish.isSoldOut ? "sold out" : null, sizes ? `Sizes: ${sizes}` : null, "view details"];
  return (
    <Pressable testID={`dish-${dish.id}`} accessibilityRole="button" accessibilityLabel={label.filter(Boolean).join(", ")} onPress={onPress} style={({ pressed }) => [styles.row, pressed && styles.pressed]}>
      <View style={styles.texts}>
        <VegetarianMark mark={dish.dietaryMark} />
        <Text style={[styles.name, dish.isSoldOut && styles.grey]}>{dish.name}</Text>
        {price ? <Text style={[styles.price, dish.isSoldOut && styles.grey]}>{price}</Text> : null}
        {dish.isSoldOut ? <SoldOutLabel /> : null}
        {dish.description ? <Text style={styles.small} numberOfLines={2}>{dish.description}</Text> : null}
        {sizes ? <Text style={styles.small} numberOfLines={2}>Sizes: {sizes}</Text> : null}
        {dish.hasAddOns ? <Text style={styles.small}>With extras to choose</Text> : null}
      </View>
      <View style={[styles.image, dish.isSoldOut && styles.greyImage]}>
        <FoodImage imageUrl={dish.imageUrl} size="small" loadedAt={loadedAt} />
      </View>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  row: { flexDirection: "row", gap: spacing.md, paddingHorizontal: spacing.md, paddingVertical: spacing.md, borderBottomWidth: 1, borderBottomColor: colors.border, backgroundColor: colors.white },
  pressed: { backgroundColor: colors.warmCreamLight },
  texts: { flex: 1, gap: spacing.xs },
  name: { ...typography.bodyStrong, color: colors.text },
  price: { ...typography.price, color: colors.text },
  grey: { color: colors.textMuted },
  small: { ...typography.small, color: colors.textMuted },
  image: { width: 104, height: 104, borderRadius: borderRadius.md, overflow: "hidden" },
  greyImage: { opacity: 0.45 },
});
