import React, { useRef, useState } from "react";
import { KeyboardAvoidingView, ScrollView, StyleSheet, Text, TextInput, type TextInputProps, View } from "react-native";
import { router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";

import type { CreateAddressRequest, CustomerAddress } from "../../api/addresses";
import { borderRadius, colors, DharmaButton, DharmaCheckbox, Notice, spacing, typography } from "../../design-system";
import { ScreenHeader } from "../marketplace/ScreenHeader";
import { formatCountry } from "../orders/orderFormat";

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

/** In the order of the form. The keyboard goes from one to the next. */
const fieldOrder: (keyof FormValues)[] = ["label", "contactName", "contactPhone", "addressLine1", "addressLine2", "city", "state", "postalCode", "country"];

type FormFieldProps = Pick<TextInputProps, "placeholder" | "keyboardType" | "autoCapitalize" | "autoComplete" | "textContentType" | "testID"> & {
  name: keyof FormValues;
  label: string;
  value: string;
  error?: string;
  hint?: string;
  onChange: (name: keyof FormValues, text: string) => void;
  onInput: (name: keyof FormValues, input: TextInput | null) => void;
  onNext: (name: keyof FormValues) => void;
};

function FormField({ name, label, error, hint, onChange, onInput, onNext, ...input }: FormFieldProps) {
  const last = name === fieldOrder[fieldOrder.length - 1];
  const [focused, setFocused] = useState(false);
  return (
    <View style={styles.field}>
      <Text style={styles.label}>{label}</Text>
      <TextInput
        {...input}
        ref={(element) => onInput(name, element)}
        style={[styles.input, focused && styles.inputFocused, Boolean(error) && styles.inputError]}
        placeholderTextColor={colors.textSubtle}
        onChangeText={(text) => onChange(name, text)}
        returnKeyType={last ? "done" : "next"}
        submitBehavior={last ? "blurAndSubmit" : "submit"}
        onSubmitEditing={() => onNext(name)}
        onFocus={() => setFocused(true)}
        onBlur={() => setFocused(false)}
        accessibilityLabel={label}
        accessibilityHint={error ?? hint}
      />
      {error ? <Text style={styles.errorText} accessibilityRole="alert">{error}</Text> : hint ? <Text style={styles.hint}>{hint}</Text> : null}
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

  const inputs = useRef<Partial<Record<keyof FormValues, TextInput | null>>>({});

  const setField = (field: keyof FormValues, text: string) => {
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
    // Goes to the first field with a problem; the form scrolls to it.
    const first = fieldOrder.find((field) => next[field]);
    if (first) inputs.current[first]?.focus();
    return first === undefined;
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

  const setInput = (name: keyof FormValues, input: TextInput | null) => {
    inputs.current[name] = input;
  };
  const focusNext = (name: keyof FormValues) => {
    const next = fieldOrder[fieldOrder.indexOf(name) + 1];
    if (next) inputs.current[next]?.focus();
  };
  const common = { onChange: setField, onInput: setInput, onNext: focusNext };
  const country = formatCountry(values.country);

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right", "bottom"]}>
      {/* Also on Android: an app that draws behind the system bars is no longer made smaller for the keyboard. */}
      <KeyboardAvoidingView style={styles.flex} behavior="padding">
        <ScreenHeader title={title} onBack={() => router.back()} />
        <ScrollView contentContainerStyle={styles.form} keyboardShouldPersistTaps="handled" showsVerticalScrollIndicator={false} testID={testID}>
          <FormField {...common} name="label" value={values.label} error={errors.label} label="Address Label" placeholder="Home / Work" testID="address-label" autoCapitalize="words" />

          <Text style={styles.section} accessibilityRole="header">Contact</Text>
          <FormField {...common} name="contactName" value={values.contactName} error={errors.contactName} label="Contact Name" placeholder="Full name" testID="address-contact-name" autoCapitalize="words" autoComplete="name" textContentType="name" />
          <FormField {...common} name="contactPhone" value={values.contactPhone} error={errors.contactPhone} label="Contact Phone" placeholder="+91 mobile number" testID="address-contact-phone" keyboardType="phone-pad" autoCapitalize="none" autoComplete="tel" textContentType="telephoneNumber" />

          <Text style={styles.section} accessibilityRole="header">Address</Text>
          <FormField {...common} name="addressLine1" value={values.addressLine1} error={errors.addressLine1} label="Address Line 1" placeholder="Flat, house number, street" testID="address-line-1" autoComplete="street-address" textContentType="fullStreetAddress" />
          <FormField {...common} name="addressLine2" value={values.addressLine2} error={errors.addressLine2} label="Address Line 2 (optional)" placeholder="Area, landmark" testID="address-line-2" />
          <FormField {...common} name="city" value={values.city} error={errors.city} label="City" placeholder="City" testID="address-city" autoCapitalize="words" textContentType="addressCity" />
          <FormField {...common} name="state" value={values.state} error={errors.state} label="State" placeholder="State" testID="address-state" autoCapitalize="words" textContentType="addressState" />
          <View style={styles.pair}>
            <View style={styles.half}>
              <FormField {...common} name="postalCode" value={values.postalCode} error={errors.postalCode} label="Postal Code" placeholder="PIN code" testID="address-postal-code" keyboardType="phone-pad" autoCapitalize="none" autoComplete="postal-code" textContentType="postalCode" />
            </View>
            <View style={styles.half}>
              <FormField {...common} name="country" value={values.country} error={errors.country} label="Country Code" placeholder="IN" hint={country !== values.country.trim().toUpperCase() ? country : undefined} testID="address-country" autoCapitalize="characters" textContentType="countryName" />
            </View>
          </View>

          <View style={styles.defaultRow}>
            {address?.isDefault ? (
              // The server would let it go, but then there would be no default address at all.
              <Text style={styles.defaultText} testID="address-stays-default">This is your default delivery address. To change that, make another address the default.</Text>
            ) : (
              <DharmaCheckbox checked={isDefault} onToggle={() => setIsDefault((current) => !current)} label="Make this my default delivery address" testID="address-is-default" />
            )}
          </View>

          {errorMessage ? (
            <Notice tone="error" testID="address-create-error" message={errorMessage} style={styles.errorBanner} />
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
  label: { ...typography.label, color: colors.text, marginBottom: spacing.xs + 2 },
  input: { ...typography.input, minHeight: 52, backgroundColor: colors.cardBackground, borderWidth: 1, borderColor: colors.controlBorder, borderRadius: borderRadius.md, paddingHorizontal: spacing.md, color: colors.text },
  inputFocused: { borderColor: colors.borderFocus },
  inputError: { borderColor: colors.borderError },
  errorText: { ...typography.small, color: colors.errorText, marginTop: spacing.xs },
  hint: { ...typography.small, color: colors.textMuted, marginTop: spacing.xs },
  section: { ...typography.heading, color: colors.text, marginTop: spacing.sm, marginBottom: 12 },
  // Beside each other, or below each other with a large system font.
  pair: { flexDirection: "row", flexWrap: "wrap", columnGap: 12 },
  half: { flexGrow: 1, flexBasis: 140 },
  defaultRow: { marginVertical: spacing.sm },
  defaultText: { ...typography.body, color: colors.textMuted },
  errorBanner: { marginBottom: spacing.md },
});
