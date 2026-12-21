import React, { useState } from "react";
import {
  KeyboardAvoidingView,
  ScrollView,
  StyleSheet,
  Text,
  View,
} from "react-native";
import { SafeAreaView } from "react-native-safe-area-context";
import { Redirect, router } from "expo-router";

import { useAuthStore } from "../../src/auth/store";
import { getErrorMessage } from "../../src/api/errors";
import {
  borderRadius,
  colors,
  DharmaButton,
  DharmaLogo,
  PhoneInput,
  spacing,
  typography,
} from "../../src/design-system";

export default function LoginScreen() {
  const [phoneNumber, setPhoneNumber] = useState("");
  const [phoneError, setPhoneError] = useState<string | null>(null);
  const [generalError, setGeneralError] = useState<string | null>(null);
  const [isOtpLoading, setIsOtpLoading] = useState(false);

  const status = useAuthStore((state) => state.status);
  const requestOtp = useAuthStore((state) => state.requestOtp);

  if (status === "authenticated") {
    return <Redirect href="/(protected)/home" />;
  }

  const normalizePhone = (raw: string): string => {
    const cleaned = raw.replace(/[^\d+]/g, "");
    if (cleaned.startsWith("+")) {
      return cleaned;
    }
    if (cleaned.length === 10) {
      return `+91${cleaned}`;
    }
    if (cleaned.startsWith("91") && cleaned.length === 12) {
      return `+${cleaned}`;
    }
    return cleaned.length > 0 ? `+91${cleaned}` : "";
  };

  const validatePhone = (raw: string): string | null => {
    const digitsOnly = raw.replace(/[^\d]/g, "");
    if (!digitsOnly) {
      return "Please enter your mobile number.";
    }
    const standardDigits =
      digitsOnly.startsWith("91") && digitsOnly.length === 12
        ? digitsOnly.slice(2)
        : digitsOnly;

    if (standardDigits.length !== 10) {
      return "Please enter a valid 10-digit mobile number.";
    }
    return null;
  };

  const handleContinueWithOtp = async () => {
    setPhoneError(null);
    setGeneralError(null);

    const error = validatePhone(phoneNumber);
    if (error) {
      setPhoneError(error);
      return;
    }

    const formatted = normalizePhone(phoneNumber);
    setIsOtpLoading(true);

    try {
      const challenge = await requestOtp(formatted, "customer-mobile-device");
      setIsOtpLoading(false);
      router.push({
        pathname: "/(public)/verify-otp",
        params: { challengeId: challenge.challengeId },
      });
    } catch (err) {
      setIsOtpLoading(false);
      const message = getErrorMessage(
        err,
        "We could not send a verification code. Please try again."
      );
      setGeneralError(message);
    }
  };

  return (
    <SafeAreaView style={styles.safeArea}>
      <KeyboardAvoidingView
        style={styles.keyboardAvoid}
        behavior="padding"
      >
        <ScrollView
          contentContainerStyle={styles.scrollContent}
          showsVerticalScrollIndicator={false}
          keyboardShouldPersistTaps="handled"
        >
          <View style={styles.cardContainer}>
            <View style={styles.logoSection}>
              <DharmaLogo size="large" />
            </View>

            <View style={styles.titleSection}>
              <Text style={styles.title} accessibilityRole="header">Login or Sign Up</Text>
              <Text style={styles.subtitle}>We will send a verification code to your mobile number.</Text>
            </View>

            {generalError ? (
              <View style={styles.errorBanner} accessibilityRole="alert">
                <Text style={styles.errorBannerText}>{generalError}</Text>
              </View>
            ) : null}

            <View style={styles.formSection}>
              <PhoneInput
                testID="phone-input"
                label="Mobile Number"
                placeholder="Enter mobile number"
                value={phoneNumber}
                onChangeText={(val) => {
                  setPhoneNumber(val);
                  if (phoneError) setPhoneError(null);
                }}
                error={phoneError}
              />

              <DharmaButton testID="otp-button" title="Continue with OTP" loading={isOtpLoading} onPress={() => void handleContinueWithOtp()} style={styles.otpButton} />
            </View>

            <Text style={styles.footerText}>New to Dharma? Your account is created when you verify your mobile number.</Text>
          </View>
        </ScrollView>
      </KeyboardAvoidingView>
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  safeArea: {
    flex: 1,
    backgroundColor: colors.warmCream,
  },
  keyboardAvoid: {
    flex: 1,
  },
  scrollContent: {
    flexGrow: 1,
    justifyContent: "center",
    alignItems: "center",
    paddingHorizontal: spacing.md,
    paddingVertical: spacing.lg,
  },
  cardContainer: {
    width: "100%",
    maxWidth: 420,
    backgroundColor: colors.cardBackground,
    paddingHorizontal: spacing.sm,
    paddingVertical: spacing.lg,
  },
  logoSection: {
    alignItems: "center",
    marginBottom: spacing.md,
  },
  titleSection: {
    alignItems: "center",
    marginBottom: spacing.lg,
  },
  title: { ...typography.display, color: colors.text, textAlign: "center" },
  subtitle: { ...typography.body, color: colors.textMuted, textAlign: "center", marginTop: spacing.xs },
  formSection: { width: "100%" },
  otpButton: { marginTop: spacing.lg },
  footerText: { ...typography.small, color: colors.textMuted, textAlign: "center", marginTop: spacing.lg },
  errorBanner: { backgroundColor: colors.errorLight, borderWidth: 1, borderColor: colors.borderError, borderRadius: borderRadius.md, padding: 12, marginBottom: spacing.md },
  errorBannerText: { ...typography.label, color: colors.errorText, textAlign: "center" },
});
