import React, { useState } from "react";
import { KeyboardAvoidingView, ScrollView, StyleSheet, Text, TextInput, View } from "react-native";
import { router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";

import type { CreateAddressRequest, CustomerAddress } from "../../api/addresses";
import { borderRadius, colors, DharmaButton, DharmaCheckbox, spacing } from "../../design-system";
import { ScreenHeader } from "../marketplace/ScreenHeader";

type FormValues = {
  label: string;
  contactName: string;
  contactPhone: string;
  addressLine1: string;
  addressLine2: string;
  city: string;
  state: string;
  postalCode: string;
  country: string;
};

const initialValues: FormValues = {
  label: "",
  contactName: "",
  contactPhone: "",
  addressLine1: "",
  addressLine2: "",
  city: "",
  state: "",
  postalCode: "",
  country: "IN",
};

const valuesOf = (address: CustomerAddress): FormValues => ({
  label: address.label,
  contactName: address.contactName,
  contactPhone: address.contactPhone,
  addressLine1: address.addressLine1,
  addressLine2: address.addressLine2 ?? "",
  city: address.city,
  state: address.state,
  postalCode: address.postalCode,
  country: address.country,
});

/** The fields that a position on the map belongs to. */
const placeFields = ["addressLine1", "addressLine2", "city", "state", "postalCode", "country"] as const;

function FormField({
  label,
  value,
  onChangeText,
  placeholder,
  error,
  keyboardType,
  autoCapitalize,
  testID,
  textContentType,
}: {
  label: string;
  value: string;
  onChangeText: (text: string) => void;
  placeholder?: string;
  error?: string | null;
  keyboardType?: "default" | "phone-pad" | "email-address";
  autoCapitalize?: "none" | "sentences" | "words" | "characters";
  testID?: string;
  textContentType?: "name" | "fullStreetAddress" | "postalCode" | "telephoneNumber" | "countryName" | "addressCity" | "addressState" | "organizationName";
}) {
  return (
    <View style={styles.field}>
      <Text style={styles.label}>{label}</Text>
      <TextInput
        testID={testID}
        style={[styles.input, Boolean(error) && styles.inputError]}
        value={value}
        onChangeText={onChangeText}
        placeholder={placeholder}
        placeholderTextColor={colors.textSubtle}
        autoCapitalize={autoCapitalize ?? "sentences"}
        keyboardType={keyboardType ?? "default"}
        textContentType={textContentType}
        accessibilityLabel={label}
      />
      {error ? (
        <Text style={styles.errorText} accessibilityRole="alert">
          {error}
        </Text>
      ) : null}
    </View>
  );
}

type AddressFormProps = {
  title: string;
  testID: string;
  /** The address to change. Without it, the form is for a new one. */
  address?: CustomerAddress;
  saving: boolean;
  errorMessage: string | null;
  onSave: (request: CreateAddressRequest) => void;
};

export function AddressForm({ title, testID, address, saving, errorMessage, onSave }: AddressFormProps) {
  const [initial] = useState(address ? valuesOf(address) : initialValues);
  const [values, setValues] = useState<FormValues>(initial);
  const [isDefault, setIsDefault] = useState(address ? address.isDefault : true);
  const [errors, setErrors] = useState<Partial<Record<keyof FormValues, string>>>({});

  const setField = (field: keyof FormValues) => (text: string) => {
    setValues((current) => ({ ...current, [field]: text }));
    setErrors((current) => ({ ...current, [field]: undefined }));
  };

  const validate = (): boolean => {
    const next: Partial<Record<keyof FormValues, string>> = {};
    if (!values.label.trim()) next.label = "Please enter a label for this address.";
    if (!values.contactName.trim()) next.contactName = "Please enter the contact name.";
    if (!values.contactPhone.trim()) next.contactPhone = "Please enter the contact phone number.";
    if (!values.addressLine1.trim()) next.addressLine1 = "Please enter address line 1.";
    if (!values.city.trim()) next.city = "Please enter the city.";
    if (!values.state.trim()) next.state = "Please enter the state.";
    const postal = values.postalCode.trim();
    if (!postal) next.postalCode = "Please enter the postal code.";
    else if (postal.length < 4 || postal.length > 20) next.postalCode = "Postal code must be between 4 and 20 characters.";
    const country = values.country.trim();
    if (!country) next.country = "Please enter the country code (for example IN).";
    else if (country.length !== 2) next.country = "Country must be a 2-letter code (for example IN).";
    setErrors(next);
    return Object.keys(next).length === 0;
  };

  const handleSave = () => {
    if (!validate()) return;
    const samePlace = address && placeFields.every((field) => values[field].trim() === initial[field].trim());
    onSave({
      ...values,
      addressLine2: values.addressLine2.trim() || null,
      latitude: samePlace ? address.latitude : null,
      longitude: samePlace ? address.longitude : null,
      isDefault,
    });
  };

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right", "bottom"]}>
      {/* Also on Android: an app that draws behind the system bars is no longer made smaller for the keyboard. */}
      <KeyboardAvoidingView style={styles.flex} behavior="padding">
        <ScreenHeader title={title} onBack={() => router.back()} />
        <ScrollView contentContainerStyle={styles.form} keyboardShouldPersistTaps="handled" showsVerticalScrollIndicator={false} testID={testID}>
          <FormField label="Address Label" value={values.label} onChangeText={setField("label")} placeholder="Home / Work" error={errors.label} testID="address-label" autoCapitalize="words" textContentType="organizationName" />
          <FormField label="Contact Name" value={values.contactName} onChangeText={setField("contactName")} placeholder="Full name" error={errors.contactName} testID="address-contact-name" autoCapitalize="words" textContentType="name" />
          <FormField label="Contact Phone" value={values.contactPhone} onChangeText={setField("contactPhone")} placeholder="+91 mobile number" error={errors.contactPhone} testID="address-contact-phone" keyboardType="phone-pad" autoCapitalize="none" textContentType="telephoneNumber" />
          <FormField label="Address Line 1" value={values.addressLine1} onChangeText={setField("addressLine1")} placeholder="Flat, house number, street" error={errors.addressLine1} testID="address-line-1" textContentType="fullStreetAddress" />
          <FormField label="Address Line 2 (optional)" value={values.addressLine2} onChangeText={setField("addressLine2")} placeholder="Area, landmark" testID="address-line-2" />
          <FormField label="City" value={values.city} onChangeText={setField("city")} placeholder="City" error={errors.city} testID="address-city" textContentType="addressCity" />
          <FormField label="State" value={values.state} onChangeText={setField("state")} placeholder="State" error={errors.state} testID="address-state" textContentType="addressState" />
          <FormField label="Postal Code" value={values.postalCode} onChangeText={setField("postalCode")} placeholder="PIN code" error={errors.postalCode} testID="address-postal-code" keyboardType="phone-pad" autoCapitalize="none" textContentType="postalCode" />
          <FormField label="Country" value={values.country} onChangeText={setField("country")} placeholder="IN" error={errors.country} testID="address-country" autoCapitalize="characters" textContentType="countryName" />

          <View style={styles.defaultRow}>
            {address?.isDefault ? (
              // The server would let it go, but then there would be no default address at all.
              <Text style={styles.defaultText} testID="address-stays-default">This is your default delivery address. To change that, make another address the default.</Text>
            ) : (
              <DharmaCheckbox checked={isDefault} onToggle={() => setIsDefault((current) => !current)} label="Make this my default delivery address" testID="address-is-default" />
            )}
          </View>

          {errorMessage ? (
            <Text style={styles.errorBanner} testID="address-create-error" accessibilityRole="alert">
              {errorMessage}
            </Text>
          ) : null}

          <DharmaButton title="Save Address" testID="save-address" loading={saving} onPress={handleSave} />
        </ScrollView>
      </KeyboardAvoidingView>
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  flex: { flex: 1 },
  safeArea: { flex: 1, backgroundColor: colors.white },
  form: { paddingHorizontal: spacing.md, paddingBottom: spacing.xxxl, paddingTop: spacing.sm },
  field: { marginBottom: spacing.md },
  label: { fontFamily: "Inter", fontSize: 14, fontWeight: "600", color: colors.text, marginBottom: spacing.xs + 2 },
  input: { minHeight: 52, backgroundColor: colors.cardBackground, borderWidth: 1.5, borderColor: colors.border, borderRadius: borderRadius.md, paddingHorizontal: spacing.md, fontFamily: "Inter", fontSize: 15, color: colors.text },
  inputError: { borderColor: colors.borderError },
  errorText: { fontFamily: "Inter", fontSize: 12, color: colors.error, marginTop: spacing.xs },
  defaultRow: { marginVertical: spacing.sm },
  defaultText: { fontFamily: "Inter", fontSize: 14, lineHeight: 20, color: colors.textMuted },
  errorBanner: { color: colors.error, fontSize: 14, fontWeight: "700", fontFamily: "Inter", marginBottom: spacing.md, textAlign: "center" },
});
