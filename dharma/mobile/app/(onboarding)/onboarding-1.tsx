import React from "react";
import { Image, Pressable, ScrollView, StyleSheet, Text, View } from "react-native";
import { SafeAreaView } from "react-native-safe-area-context";
import { router } from "expo-router";

import { borderRadius, colors, DharmaButton, DharmaLogo, OnboardingPagination, spacing, typography } from "../../src/design-system";
import { bannerPhoto } from "../../src/features/marketplace/marketplaceImages";

export default function OnboardingScreen1() {
  return (
    <SafeAreaView style={styles.safeArea}>
      <ScrollView contentContainerStyle={styles.scrollContent} showsVerticalScrollIndicator={false} bounces={false}>
        <View style={styles.content}>
          <DharmaLogo variant="light" />
          <View testID="onboarding-photo" style={styles.photoFrame}>
            <Image source={bannerPhoto} style={styles.photo} resizeMode="cover" accessible={false} />
          </View>
          <View style={styles.text}>
            <Text style={styles.headline} accessibilityRole="header">Bring Divinity to Your Home</Text>
            <Text style={styles.subtitle}>Order pooja samagri for your daily pooja and special occasions.</Text>
          </View>
          <View style={styles.bottom}>
            <OnboardingPagination currentStep={1} totalSteps={2} light />
            <DharmaButton testID="onboarding-get-started-button" title="Get Started" variant="cream" onPress={() => router.push("/(onboarding)/onboarding-2")} />
            <Pressable testID="onboarding-login-link" accessibilityRole="link" accessibilityLabel="Already have an account? Login" onPress={() => router.push("/(public)/login")} style={styles.login}>
              <Text style={styles.loginText}>Already have an account? <Text style={styles.loginLink}>Login</Text></Text>
            </Pressable>
          </View>
        </View>
      </ScrollView>
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.primary },
  scrollContent: { flexGrow: 1, alignItems: "center", paddingHorizontal: spacing.lg, paddingVertical: spacing.lg },
  content: { flex: 1, width: "100%", maxWidth: 420, alignItems: "center", gap: spacing.lg },
  // The frame takes the free height, at least 150; the photo only fills it. A photo that sizes itself uses its own height and pushes the buttons off a low screen.
  photoFrame: { width: "100%", flexGrow: 1, flexBasis: 150, minHeight: 150, maxHeight: 420, borderRadius: borderRadius.lg, overflow: "hidden" },
  photo: { position: "absolute", top: 0, left: 0, width: "100%", height: "100%" },
  text: { width: "100%" },
  headline: { ...typography.display, color: colors.white, textAlign: "center" },
  subtitle: { ...typography.body, color: colors.white, textAlign: "center", marginTop: spacing.sm },
  bottom: { width: "100%", marginTop: "auto" },
  login: { minHeight: 48, alignItems: "center", justifyContent: "center", marginTop: spacing.sm },
  loginText: { ...typography.body, color: colors.white },
  loginLink: { ...typography.bodyStrong, color: colors.white, textDecorationLine: "underline" },
});
