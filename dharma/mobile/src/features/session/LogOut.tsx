import React, { useRef, useState } from "react";
import { StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";

import { useAuthStore } from "../../auth/store";
import { borderRadius, colors, DharmaButton, spacing } from "../../design-system";
import { useCheckout } from "../orders/checkoutStore";

/** Logging out takes a new code by SMS to undo, so it asks first. */
export function LogOut() {
  const logout = useAuthStore((state) => state.logout);
  const { attempt } = useCheckout();
  const [asking, setAsking] = useState(false);
  const [leaving, setLeaving] = useState(false);
  const started = useRef(false);

  const signOut = () => {
    if (started.current) return;
    started.current = true;
    setLeaving(true);
    void logout().finally(() => router.replace("/(public)/login"));
  };

  if (!asking) return <DharmaButton testID="logout" title="Log Out" variant="outline" onPress={() => setAsking(true)} />;
  return (
    <View style={styles.question} testID="logout-question">
      <Text style={styles.questionTitle}>Do you want to log out?</Text>
      <Text style={styles.questionText}>
        {attempt ? "Your last order is not confirmed yet. You can finish it when you log in again on this device." : "You need your phone number to log in again."}
      </Text>
      <DharmaButton testID="logout-confirm" title="Yes, Log Out" size="medium" loading={leaving} onPress={signOut} />
      <DharmaButton testID="logout-stay" title="Stay Logged In" variant="outline" size="medium" disabled={leaving} onPress={() => setAsking(false)} />
    </View>
  );
}

const styles = StyleSheet.create({
  question: { gap: spacing.sm, padding: spacing.md, borderRadius: borderRadius.lg, borderWidth: 1, borderColor: colors.border },
  questionTitle: { fontFamily: "Inter", fontSize: 16, fontWeight: "800", color: colors.text },
  questionText: { fontFamily: "Inter", fontSize: 14, lineHeight: 20, color: colors.textMuted },
});
