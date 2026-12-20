import React, { useState } from "react";
import { Pressable, ScrollView, StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";

import { useAuthStore } from "../../src/auth/store";
import { borderRadius, colors, DharmaButton, LineIcon, type LineIconName, spacing } from "../../src/design-system";
import { MarketplaceTabBar } from "../../src/features/marketplace/MarketplaceTabBar";
import { useCheckout } from "../../src/features/orders/checkoutStore";

/** What the app knows about the customer, and the way to sign out. */
export default function ProfileScreen() {
  const user = useAuthStore((state) => state.user);
  const logout = useAuthStore((state) => state.logout);
  const { locked } = useCheckout();
  const [leaving, setLeaving] = useState(false);

  const signOut = () => {
    setLeaving(true);
    void logout().finally(() => router.replace("/(public)/login"));
  };

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right"]}>
      <Text style={styles.title} accessibilityRole="header">My Profile</Text>
      <ScrollView style={styles.fill} contentContainerStyle={styles.content}>
        <View style={styles.person}>
          <View style={styles.avatar}>
            <LineIcon name="profile" size={30} color={colors.primary} />
          </View>
          <Text style={styles.name} numberOfLines={2}>{user?.displayName?.trim() || "Devotee"}</Text>
        </View>
        <View style={styles.menu}>
          <Row icon="orders" label="My Orders" onPress={() => router.replace("/(protected)/orders")} />
          <View style={styles.divider} />
          <Row icon="pin" label="Delivery Address" disabled={locked} onPress={() => router.push("/(protected)/address-select")} />
        </View>
        <DharmaButton testID="logout" title="Log Out" variant="outline" size="medium" loading={leaving} onPress={signOut} />
      </ScrollView>
      <MarketplaceTabBar activeTab="profile" />
    </SafeAreaView>
  );
}

function Row({ icon, label, disabled = false, onPress }: { icon: LineIconName; label: string; disabled?: boolean; onPress: () => void }) {
  return (
    <Pressable accessibilityRole="button" accessibilityLabel={label} accessibilityState={{ disabled }} disabled={disabled} onPress={onPress} style={[styles.row, disabled && styles.rowDisabled]}>
      <LineIcon name={icon} size={22} color={colors.primary} />
      <Text style={styles.rowText}>{label}</Text>
      <LineIcon name="chevron-right" size={18} color={colors.textMuted} />
    </Pressable>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  fill: { flex: 1 },
  title: { fontFamily: "Inter", fontSize: 22, fontWeight: "800", color: colors.text, paddingHorizontal: spacing.md, paddingVertical: spacing.md },
  content: { paddingHorizontal: spacing.md, paddingBottom: spacing.lg, gap: spacing.lg },
  person: { flexDirection: "row", alignItems: "center", gap: spacing.md },
  avatar: { width: 60, height: 60, borderRadius: 30, alignItems: "center", justifyContent: "center", backgroundColor: colors.primaryLight },
  name: { flex: 1, fontFamily: "Inter", fontSize: 20, fontWeight: "700", color: colors.text },
  menu: { borderWidth: 1, borderColor: colors.border, borderRadius: borderRadius.lg },
  row: { minHeight: 56, flexDirection: "row", alignItems: "center", gap: 14, paddingHorizontal: spacing.md },
  rowDisabled: { opacity: 0.45 },
  rowText: { flex: 1, fontFamily: "Inter", fontSize: 16, fontWeight: "600", color: colors.text },
  divider: { height: 1, backgroundColor: colors.border, marginLeft: 52 },
});
