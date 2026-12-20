import React from "react";
import { ScrollView, StyleSheet, Text } from "react-native";
import Svg, { Circle, Ellipse, Path } from "react-native-svg";

import { colors, DharmaButton, spacing } from "../../design-system";

export function EmptyCart({ onShop, testID = "cart-empty" }: { onShop: () => void; testID?: string }) {
  return (
    <ScrollView testID={testID} contentContainerStyle={styles.content}>
      <BasketIllustration />
      <Text style={styles.title}>Your cart is empty</Text>
      <Text style={styles.text}>Add sacred essentials for your next pooja.</Text>
      <DharmaButton title="Shop Now" onPress={onShop} style={styles.action} />
    </ScrollView>
  );
}

/** Decorative: a shopping basket with a lit diya and marigolds. */
function BasketIllustration() {
  return (
    <Svg width={220} height={180} viewBox="0 0 220 180" accessibilityElementsHidden importantForAccessibility="no-hide-descendants">
      <Circle cx={110} cy={88} r={80} fill={colors.primaryLight} />
      <Circle cx={110} cy={50} r={26} fill={colors.saffronLight} />
      <Ellipse cx={110} cy={164} rx={66} ry={6} fill={colors.warmCreamDark} />
      <Path d="M68 96C68 42 152 42 152 96" stroke={colors.primary} strokeWidth={6} fill="none" strokeLinecap="round" />
      <Path d="M110 34c10 12 10 24 0 30-10-6-10-18 0-30z" fill={colors.saffron} />
      <Path d="M84 70h52c-2 16-12 24-26 24S86 86 84 70z" fill={colors.saffronDark} />
      {[72, 148].map((x) => (
        <React.Fragment key={x}>
          {[0, 60, 120, 180, 240, 300].map((angle) => (
            <Circle key={angle} cx={x + 8 * Math.cos((angle * Math.PI) / 180)} cy={86 + 8 * Math.sin((angle * Math.PI) / 180)} r={6} fill={colors.saffron} />
          ))}
          <Circle cx={x} cy={86} r={5} fill={colors.saffronDark} />
        </React.Fragment>
      ))}
      <Path d="M50 94h120l-12 60a8 8 0 0 1-8 6H70a8 8 0 0 1-8-6z" fill={colors.primary} />
      <Path d="M80 108l5 38M110 108v38M140 108l-5 38" stroke={colors.white} strokeOpacity={0.45} strokeWidth={4} strokeLinecap="round" />
    </Svg>
  );
}

const styles = StyleSheet.create({
  content: { flexGrow: 1, alignItems: "center", justifyContent: "center", padding: spacing.lg },
  title: { fontFamily: "Inter", color: colors.text, fontSize: 22, fontWeight: "800", textAlign: "center", marginTop: spacing.lg },
  text: { fontFamily: "Inter", color: colors.textMuted, fontSize: 15, lineHeight: 22, textAlign: "center", marginTop: spacing.sm },
  action: { marginTop: spacing.lg, maxWidth: 280 },
});
