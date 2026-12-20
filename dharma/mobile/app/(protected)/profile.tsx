import React from "react";
import { Pressable, ScrollView, StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";

import { useAuthStore } from "../../src/auth/store";
import { borderRadius, colors, LineIcon, type LineIconName, spacing } from "../../src/design-system";
import { MarketplaceTabBar } from "../../src/features/marketplace/MarketplaceTabBar";
import { LogOut } from "../../src/features/session/LogOut";

/** What the server tells the app about the customer, their orders and addresses, and the way to sign out. */
export default function ProfileScreen() {
  const user = useAuthStore((state) => state.user);
  const name = user?.displayName?.trim();

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right"]}>
      <Text style={styles.title} accessibilityRole="header">My Profile</Text>
      <ScrollView style={styles.fill} contentContainerStyle={styles.content} testID="profile-content">
        <View style={styles.person}>
          <View style={styles.avatar}>
            <LineIcon name="profile" size={30} color={colors.white} />
          </View>
          <View style={styles.fill}>
            <Text style={styles.greeting}>Namaste</Text>
            <Text style={styles.name} testID="profile-greeting" numberOfLines={2}>{name || "Devotee"}</Text>
          </View>
        </View>

        <Section title="Shopping">
          <Row icon="orders" label="My Orders" text="Status, details and cancellation" onPress={() => router.replace("/(protected)/orders")} />
          <View style={styles.divider} />
          <Row icon="pin" label="Saved Addresses" text="Add, change or delete addresses" onPress={() => router.push("/(protected)/addresses")} />
        </Section>

        <Section title="Account Details">
          <View style={styles.detail} testID="profile-name" accessible accessibilityLabel={`Name: ${name || "Not provided"}`}>
            <Text style={styles.detailLabel}>Name</Text>
            <Text style={styles.detailValue}>{name || "Not provided"}</Text>
          </View>
        </Section>

        <LogOut />
      </ScrollView>
      <MarketplaceTabBar activeTab="profile" />
    </SafeAreaView>
  );
}

function Section({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <View>
      <Text style={styles.sectionTitle} accessibilityRole="header">{title}</Text>
      <View style={styles.card}>{children}</View>
    </View>
  );
}

function Row({ icon, label, text, onPress }: { icon: LineIconName; label: string; text: string; onPress: () => void }) {
  return (
    <Pressable accessibilityRole="button" accessibilityLabel={label} accessibilityHint={text} onPress={onPress} style={({ pressed }) => [styles.row, pressed && styles.pressed]}>
      <View style={styles.rowIcon}><LineIcon name={icon} size={22} color={colors.primary} /></View>
      <View style={styles.fill}>
        <Text style={styles.rowLabel}>{label}</Text>
        <Text style={styles.rowText}>{text}</Text>
      </View>
      <LineIcon name="chevron-right" size={18} color={colors.textMuted} />
    </Pressable>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  fill: { flex: 1, minWidth: 0 },
  title: { fontFamily: "Inter", fontSize: 22, fontWeight: "800", color: colors.text, padding: spacing.md },
  content: { paddingHorizontal: spacing.md, paddingBottom: spacing.lg, gap: spacing.lg },
  person: { flexDirection: "row", alignItems: "center", gap: spacing.md, padding: spacing.md, borderRadius: borderRadius.lg, backgroundColor: colors.primaryLight },
  avatar: { width: 60, height: 60, borderRadius: 30, alignItems: "center", justifyContent: "center", backgroundColor: colors.primary },
  greeting: { fontFamily: "Inter", fontSize: 14, color: colors.textMuted },
  name: { fontFamily: "Inter", fontSize: 20, fontWeight: "800", color: colors.text },
  sectionTitle: { fontFamily: "Inter", fontSize: 17, fontWeight: "800", color: colors.text, marginBottom: spacing.sm },
  card: { borderWidth: 1, borderColor: colors.border, borderRadius: borderRadius.lg, overflow: "hidden" },
  row: { minHeight: 68, flexDirection: "row", alignItems: "center", gap: 12, paddingHorizontal: spacing.md, paddingVertical: 10 },
  pressed: { backgroundColor: colors.warmCreamLight },
  rowIcon: { width: 40, height: 40, borderRadius: 20, alignItems: "center", justifyContent: "center", backgroundColor: colors.primaryLight },
  rowLabel: { fontFamily: "Inter", fontSize: 16, fontWeight: "700", color: colors.text },
  rowText: { fontFamily: "Inter", fontSize: 13, color: colors.textMuted, marginTop: 2 },
  divider: { height: 1, backgroundColor: colors.border, marginLeft: 68 },
  detail: { flexDirection: "row", flexWrap: "wrap", justifyContent: "space-between", columnGap: spacing.md, padding: spacing.md },
  detailLabel: { fontFamily: "Inter", fontSize: 15, color: colors.textMuted },
  detailValue: { flexShrink: 1, fontFamily: "Inter", fontSize: 15, fontWeight: "700", color: colors.text },
});
