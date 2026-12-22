import React from "react";
import { Image, ScrollView, StyleSheet, Text, View } from "react-native";
import { SafeAreaView } from "react-native-safe-area-context";
import { router } from "expo-router";

import { useAuthStore } from "../../src/auth/store";
import { borderRadius, colors, DharmaButton, LineIcon, type LineIconName, OnboardingPagination, spacing, typography, useLowScreen } from "../../src/design-system";
import { categoryPhoto } from "../../src/features/marketplace/marketplaceImages";

/** Only what the app can do today. */
const features: { icon: LineIconName; title: string; text: string }[] = [
  { icon: "search", title: "Find pooja samagri", text: "Browse by category or search by name." },
  { icon: "pin", title: "Save your addresses", text: "Choose where each order should go." },
  { icon: "orders", title: "Follow your orders", text: "See the status of every order in the app." },
];

export default function OnboardingScreen2() {
  const setOnboardingCompleted = useAuthStore((state) => state.setOnboardingCompleted);

  const lowScreen = useLowScreen();

  const finish = async () => {
    await setOnboardingCompleted(true);
    router.replace("/(public)/login");
  };

  return (
    <SafeAreaView style={styles.safeArea}>
      <ScrollView contentContainerStyle={[styles.scrollContent, lowScreen && styles.scrollLow]} showsVerticalScrollIndicator={false}>
        <View style={[styles.content, lowScreen && styles.contentLow]}>
          <View style={styles.photos}>
            {["Diyas", "Flowers", "Incense"].map((name) => <Image key={name} source={categoryPhoto(name)} style={[styles.photo, lowScreen && styles.photoLow]} resizeMode="cover" accessible={false} />)}
          </View>
          <Text style={styles.heading} accessibilityRole="header">Pooja samagri made simple</Text>
          <View style={styles.features}>
            {features.map(({ icon, title, text }) => (
              <View key={title} style={styles.feature} accessible accessibilityLabel={`${title}. ${text}`}>
                <View style={styles.icon}><LineIcon name={icon} color={colors.primary} /></View>
                <View style={styles.featureText}>
                  <Text style={styles.title}>{title}</Text>
                  <Text style={styles.text}>{text}</Text>
                </View>
              </View>
            ))}
          </View>
          <View style={styles.bottom}>
            <OnboardingPagination currentStep={2} totalSteps={2} />
            <DharmaButton testID="onboarding-finish-button" title="Continue" onPress={() => void finish()} />
          </View>
        </View>
      </ScrollView>
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  scrollContent: { flexGrow: 1, alignItems: "center", paddingHorizontal: spacing.lg, paddingVertical: spacing.lg },
  content: { flex: 1, width: "100%", maxWidth: 420, gap: spacing.lg },
  contentLow: { gap: spacing.md },
  scrollLow: { paddingVertical: spacing.sm },
  photos: { flexDirection: "row", gap: spacing.sm },
  photo: { flex: 1, height: 150, borderRadius: borderRadius.md },
  photoLow: { height: 84 },
  heading: { ...typography.display, color: colors.text },
  features: { gap: spacing.lg },
  feature: { flexDirection: "row", alignItems: "center", gap: spacing.md },
  icon: { width: 48, height: 48, borderRadius: borderRadius.md, alignItems: "center", justifyContent: "center", backgroundColor: colors.primaryLight },
  featureText: { flex: 1 },
  title: { ...typography.bodyStrong, color: colors.text },
  text: { ...typography.body, color: colors.textMuted },
  bottom: { marginTop: "auto" },
});
