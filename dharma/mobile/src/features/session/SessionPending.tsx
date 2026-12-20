import React, { useCallback, useEffect, useRef, useState } from "react";
import { AppState, ScrollView, StyleSheet, Text, View } from "react-native";
import { SafeAreaView } from "react-native-safe-area-context";

import { useAuthStore } from "../../auth/store";
import { colors, DharmaButton, DharmaLogo, spacing } from "../../design-system";
import { LogOut } from "./LogOut";

/**
 * The app has no way to learn that the connection is back, so it tries: soon at first, then every 30 seconds, about ten minutes in all.
 * After that only the customer, or coming back to the app, starts again.
 */
export const retryDelaysMs = [3_000, 5_000, 10_000, 20_000, ...Array<number>(20).fill(30_000)];

/** Instead of the login while there is a stored session that the server could not be asked about. Leaves by itself when the state changes. */
export function SessionPending() {
  const bootstrap = useAuthStore((state) => state.bootstrap);
  const [trying, setTrying] = useState(false);
  const [retries, setRetries] = useState(0);
  const [inForeground, setInForeground] = useState(true);
  const running = useRef(false);

  const attempt = useCallback(async () => {
    if (running.current) return;
    running.current = true;
    setTrying(true);
    await bootstrap();
    running.current = false;
    setTrying(false);
  }, [bootstrap]);

  const startAgain = useCallback(() => {
    setRetries(0);
    void attempt();
  }, [attempt]);

  useEffect(() => {
    if (trying || !inForeground || retries >= retryDelaysMs.length) return;
    const timer = setTimeout(() => {
      setRetries(retries + 1);
      void attempt();
    }, retryDelaysMs[retries]);
    return () => clearTimeout(timer);
  }, [trying, inForeground, retries, attempt]);

  // The connection is often switched on outside the app.
  useEffect(() => {
    let wasInBackground = false;
    const subscription = AppState.addEventListener("change", (state) => {
      if (state === "background") {
        wasInBackground = true;
        setInForeground(false);
      } else if (state === "active" && wasInBackground) {
        wasInBackground = false;
        setInForeground(true);
        startAgain();
      }
    });
    return () => subscription.remove();
  }, [startAgain]);

  return (
    <SafeAreaView style={styles.safeArea} testID="session-pending">
      <ScrollView contentContainerStyle={styles.content}>
        <View style={styles.logo}>
          <DharmaLogo size="large" />
        </View>
        <Text style={styles.title} accessibilityRole="header">We can&apos;t reach Dharma right now</Text>
        <Text style={styles.text}>Please check your internet connection. Your login is saved on this device, so you don&apos;t need a new code.</Text>
        <DharmaButton testID="session-retry" title="Try Again" loading={trying} onPress={startAgain} />
        <LogOut />
      </ScrollView>
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  content: { flexGrow: 1, justifyContent: "center", gap: spacing.md, padding: spacing.lg },
  logo: { alignItems: "center", marginBottom: spacing.md },
  title: { fontFamily: "Inter", fontSize: 20, fontWeight: "800", color: colors.text, textAlign: "center" },
  text: { fontFamily: "Inter", fontSize: 15, lineHeight: 22, color: colors.textMuted, textAlign: "center", marginBottom: spacing.sm },
});
