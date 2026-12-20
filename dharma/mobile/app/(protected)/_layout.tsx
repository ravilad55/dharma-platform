import React, { useEffect } from "react";
import { ActivityIndicator, StyleSheet, View } from "react-native";
import { Redirect, Stack } from "expo-router";
import { useQueryClient } from "@tanstack/react-query";

import { useAuthStore } from "../../src/auth/store";
import { colors } from "../../src/design-system";
import { useOrderReviewStore } from "../../src/features/orders/orderReviewStore";
import { SessionPending } from "../../src/features/session/SessionPending";

/** Tabs change without the sliding animation of a deeper screen. */
const tabScreens = ["home", "categories", "orders/index", "profile"];

export default function ProtectedLayout() {
  const queryClient = useQueryClient();
  const status = useAuthStore((state) => state.status);
  const bootstrap = useAuthStore((state) => state.bootstrap);
  const restoring = status === "bootstrapping";
  const signedOut = status === "unauthenticated";

  // Cart, addresses and orders belong to the customer who signed out. The next one must not see them, not even for a moment.
  useEffect(() => {
    if (!signedOut) return;
    queryClient.clear();
    useOrderReviewStore.getState().setSelectedAddressId(null);
  }, [signedOut, queryClient]);

  // A screen that was opened directly, without the start page that normally restores the session. Its requests must wait for it.
  useEffect(() => {
    if (restoring) void bootstrap();
  }, [restoring, bootstrap]);

  if (restoring) {
    return (
      <View style={styles.restoring}>
        <ActivityIndicator size="large" color={colors.primary} accessibilityLabel="Restoring session" />
      </View>
    );
  }
  if (status === "sessionPending") return <SessionPending />;
  if (signedOut) return <Redirect href="/(public)/login" />;
  return (
    <Stack screenOptions={{ headerShown: false }}>
      {tabScreens.map((name) => <Stack.Screen key={name} name={name} options={{ animation: "none" }} />)}
    </Stack>
  );
}

const styles = StyleSheet.create({
  restoring: { flex: 1, alignItems: "center", justifyContent: "center", backgroundColor: colors.white },
});
