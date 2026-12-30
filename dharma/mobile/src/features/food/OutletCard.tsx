import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";

import type { FoodOutlet } from "../../api/food";
import { borderRadius, colors, shadows, Skeleton, spacing, typography } from "../../design-system";
import { FoodImage } from "./FoodImage";
import { StateLine } from "./FoodParts";
import { cardServices, kindText, openingText } from "./foodText";
import { outletRoute } from "./foodRoutes";

export const placeText = ({ city, state }: FoodOutlet["area"]) => [city, state].filter(Boolean).join(", ");

/** The API has no picture of an outlet yet, so every card has the drawing of its kind and not the picture of some dish. */
export function OutletCard({ outlet, pin }: { outlet: FoodOutlet; pin: string | null }) {
  const opening = openingText(outlet.opening);
  const services = cardServices(outlet, pin);
  const place = placeText(outlet.area);
  return (
    <Pressable
      testID={`outlet-${outlet.id}`}
      accessibilityRole="button"
      accessibilityLabel={[outlet.name, kindText(outlet.kind), place, opening.text, ...services.map((service) => service.text), "view menu"].join(", ")}
      onPress={() => router.push(outletRoute(outlet.id))}
      style={({ pressed }) => [styles.card, pressed && styles.pressed]}
    >
      <View style={styles.image}>
        <FoodImage size="small" icon={outlet.kind === "cloud_kitchen" ? "chef" : "bowl"} />
      </View>
      <View style={styles.texts}>
        <Text style={styles.name} numberOfLines={2}>{outlet.name}</Text>
        <Text style={styles.kind} numberOfLines={2}>{kindText(outlet.kind)} · {place}</Text>
        <StateLine state={opening} icon="clock" style={styles.opening} />
        {services.map((service) => <StateLine key={service.text} state={service} />)}
      </View>
    </Pressable>
  );
}

export function OutletCardSkeletons() {
  return (
    <View testID="outlets-loading" style={styles.skeletons}>
      {[0, 1, 2, 3].map((index) => (
        <View key={index} style={styles.card}>
          <Skeleton width={88} height={104} radius={borderRadius.md} />
          <View style={[styles.texts, styles.skeletonTexts]}>
            <Skeleton width="70%" height={18} />
            <Skeleton width="55%" height={14} />
            <Skeleton width="80%" height={14} />
          </View>
        </View>
      ))}
    </View>
  );
}

const styles = StyleSheet.create({
  card: { flexDirection: "row", gap: 12, padding: 12, borderWidth: 1, borderColor: colors.border, borderRadius: borderRadius.lg, backgroundColor: colors.white, ...shadows.sm },
  pressed: { opacity: 0.85 },
  image: { width: 88, minHeight: 104, borderRadius: borderRadius.md, overflow: "hidden" },
  texts: { flex: 1, gap: 3 },
  name: { ...typography.bodyStrong, color: colors.text },
  kind: { ...typography.small, color: colors.textMuted },
  opening: { marginTop: spacing.xs },
  skeletons: { gap: 12 },
  skeletonTexts: { gap: 12, paddingTop: spacing.xs },
});
