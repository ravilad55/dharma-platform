import React, { useState } from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";

import type { FoodOutletDetails, FoodServiceability } from "../../api/food";
import { borderRadius, colors, LineIcon, spacing, typography } from "../../design-system";
import { FoodImage } from "./FoodImage";
import { StateLine } from "./FoodParts";
import { closureText, deliveryText, kindText, openingText, takeawayText, weekText } from "./foodText";
import { placeText } from "./OutletCard";

type OutletHeadProps = {
  outlet: FoodOutletDetails;
  pin: string | null;
  /** The answer for the PIN code. Undefined without one, while it is being asked and after a failure. */
  serviceability: FoodServiceability | undefined;
  serviceabilityFailed: boolean;
  onRetryServiceability: () => void;
  onChangePin: () => void;
};

/** Everything about the outlet above its menu. */
export function OutletHead({ outlet, pin, serviceability, serviceabilityFailed, onRetryServiceability, onChangePin }: OutletHeadProps) {
  const [showsHours, setShowsHours] = useState(false);
  const opening = openingText(outlet.opening);
  const closure = outlet.closure ? closureText(outlet.closure) : null;
  // The server sends no address of a cloud kitchen. If it ever did by mistake, it would not appear here either.
  const address = outlet.kind === "restaurant" ? outlet.address : null;
  const description = outlet.description?.trim();
  // The outlet was loaded without the PIN code. What it says about delivery holds for everybody only if it is not about the area.
  const delivery = !pin || outlet.delivery === "not_offered" ? deliveryText(outlet.delivery, null) : serviceability ? deliveryText(serviceability.delivery, pin) : null;
  return (
    <View style={styles.head} testID="outlet-head">
      <View style={styles.image}>
        <FoodImage size="large" icon={outlet.kind === "cloud_kitchen" ? "chef" : "bowl"} />
      </View>
      <View style={styles.block}>
        <Text style={styles.name} accessibilityRole="header">{outlet.name}</Text>
        <Text style={styles.kind}>{kindText(outlet.kind)} · {placeText(outlet.area)}</Text>
        {description ? <Text style={styles.description}>{description}</Text> : null}
      </View>

      <View style={styles.block}>
        <StateLine testID="outlet-opening" state={opening} icon="clock" />
        {closure ? <StateLine testID="outlet-closure" state={{ text: closure, tone: "no" }} icon="alert" /> : null}
        <StateLine testID="outlet-takeaway" state={takeawayText(serviceability?.takeaway ?? outlet.takeaway)} />
        {delivery ? (
          <StateLine testID="outlet-delivery" state={delivery} />
        ) : serviceabilityFailed ? (
          <View style={styles.pinRow}>
            <StateLine testID="outlet-delivery" state={{ text: `Delivery to ${pin} could not be checked`, tone: "ask" }} style={styles.fill} />
            <Pressable testID="retry-serviceability" accessibilityRole="button" accessibilityLabel="Check delivery again" onPress={onRetryServiceability} style={styles.link}><Text style={styles.linkText}>Try Again</Text></Pressable>
          </View>
        ) : (
          <StateLine testID="outlet-delivery" state={{ text: `Checking delivery to ${pin} …`, tone: "ask" }} />
        )}
        {outlet.services.dineIn ? <StateLine testID="outlet-dine-in" state={{ text: "Dine-in", tone: "yes" }} /> : null}
        {outlet.delivery !== "not_offered" ? (
          <Pressable testID="change-pin" accessibilityRole="button" accessibilityLabel={pin ? "Change PIN code" : "Add PIN code"} onPress={onChangePin} style={styles.pinButton}>
            <LineIcon name="pin" size={18} color={colors.primary} />
            <Text style={styles.linkText}>{pin ? "Change PIN Code" : "Add PIN Code"}</Text>
          </Pressable>
        ) : null}
      </View>

      <View style={styles.facts}>
        {address ? <Fact label="Address" value={[address.line1, address.line2, outlet.area.city, `${outlet.area.state} ${address.postalCode}`].filter(Boolean).join(", ")} testID="outlet-address" /> : null}
        {outlet.fssaiNumber ? <Fact label="FSSAI licence" value={outlet.fssaiNumber} testID="outlet-fssai" /> : null}
        {outlet.hours.length > 0 ? (
          <Pressable testID="toggle-hours" accessibilityRole="button" accessibilityLabel="Opening hours" accessibilityState={{ expanded: showsHours }} aria-expanded={showsHours} onPress={() => setShowsHours(!showsHours)} style={styles.toggle}>
            <Text style={styles.toggleText}>Opening hours</Text>
            <LineIcon name="chevron-down" size={18} color={colors.primary} style={showsHours ? styles.turned : undefined} />
          </Pressable>
        ) : null}
        {showsHours ? <View testID="outlet-hours">{weekText(outlet.hours).map(({ day, text }) => <Fact key={day} label={day} value={text} />)}</View> : null}
      </View>
    </View>
  );
}

function Fact({ label, value, testID }: { label: string; value: string; testID?: string }) {
  return (
    <View style={styles.fact} accessible accessibilityLabel={`${label}: ${value}`} testID={testID}>
      <Text style={styles.factLabel}>{label}</Text>
      <Text style={styles.factValue}>{value}</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  head: { gap: spacing.md, paddingHorizontal: spacing.md, paddingBottom: spacing.md },
  fill: { flex: 1 },
  image: { height: 128, borderRadius: borderRadius.lg, overflow: "hidden" },
  block: { gap: 6 },
  name: { ...typography.display, color: colors.text },
  kind: { ...typography.body, color: colors.textMuted },
  description: { ...typography.body, color: colors.text },
  pinRow: { flexDirection: "row", alignItems: "center", gap: spacing.sm },
  pinButton: { minHeight: 44, flexDirection: "row", alignItems: "center", alignSelf: "flex-start", gap: 6 },
  link: { minHeight: 44, justifyContent: "center", paddingHorizontal: spacing.sm },
  linkText: { ...typography.buttonSmall, color: colors.primary },
  facts: { borderTopWidth: 1, borderTopColor: colors.border, paddingTop: spacing.sm },
  fact: { flexDirection: "row", gap: spacing.md, paddingVertical: 6 },
  factLabel: { ...typography.small, width: 100, color: colors.textMuted },
  factValue: { ...typography.label, flex: 1, color: colors.text },
  toggle: { minHeight: 44, flexDirection: "row", alignItems: "center", justifyContent: "space-between" },
  toggleText: { ...typography.buttonSmall, color: colors.primary },
  turned: { transform: [{ rotate: "180deg" }] },
});
