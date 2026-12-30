import React, { useState } from "react";
import { StyleSheet, Text, TextInput, View } from "react-native";

import { borderRadius, colors, DharmaButton, spacing, typography } from "../../design-system";
import { BottomSheet } from "./BottomSheet";
import { isPin, PIN_RULE, type useFoodPin } from "./pinStore";

type PinSheetProps = Pick<ReturnType<typeof useFoodPin>, "pin" | "typed" | "addressPin" | "addressLabel" | "choose"> & { onClose: () => void };

/** For food only: it changes neither the selected address nor a running checkout. */
export function PinSheet({ pin, typed, addressPin, addressLabel, choose, onClose }: PinSheetProps) {
  const [text, setText] = useState(pin ?? "");
  const [refused, setRefused] = useState(false);

  const change = (value: string) => {
    setText(value.replace(/\D/g, "").slice(0, 6));
    setRefused(false);
  };
  const close = (chosen: string | null) => {
    choose(chosen);
    onClose();
  };
  const save = () => (isPin(text) ? close(text) : setRefused(true));

  return (
    <BottomSheet title="Where should food be delivered?" testID="pin-sheet" onClose={onClose} footer={<DharmaButton testID="pin-save" title="Save PIN Code" onPress={save} />}>
      <View>
        <Text style={styles.label}>PIN code</Text>
        <TextInput
          testID="pin-input"
          accessibilityLabel="PIN code"
          accessibilityHint={PIN_RULE}
          value={text}
          onChangeText={change}
          onSubmitEditing={save}
          keyboardType="number-pad"
          returnKeyType="done"
          autoComplete="postal-code"
          textContentType="postalCode"
          placeholder="6 digits"
          placeholderTextColor={colors.textMuted}
          style={[styles.input, refused && styles.inputError]}
        />
        {refused ? <Text testID="pin-error" style={styles.error} accessibilityRole="alert" accessibilityLiveRegion="polite">{PIN_RULE}</Text> : null}
      </View>
      {/* Null: from now on the address counts again. */}
      {addressPin && addressPin !== pin ? (
        <DharmaButton testID="pin-from-address" title={`Use ${addressPin} from my address${addressLabel ? ` “${addressLabel}”` : ""}`} variant="secondary" size="medium" onPress={() => close(null)} />
      ) : null}
      {typed && !addressPin ? <DharmaButton testID="pin-remove" title="Remove PIN Code" variant="outline" size="medium" onPress={() => close(null)} /> : null}
      <Text style={styles.note}>The PIN code shows which restaurants and kitchens deliver to you. It stays on this device until you log out. Your saved addresses do not change.</Text>
    </BottomSheet>
  );
}

const styles = StyleSheet.create({
  label: { ...typography.label, color: colors.text, marginBottom: spacing.xs },
  input: { ...typography.input, fontSize: 18, letterSpacing: 2, minHeight: 52, paddingHorizontal: spacing.md, borderWidth: 1, borderColor: colors.controlBorder, borderRadius: borderRadius.md, color: colors.text, backgroundColor: colors.white },
  inputError: { borderColor: colors.borderError },
  error: { ...typography.small, color: colors.errorText, marginTop: spacing.xs },
  note: { ...typography.small, color: colors.textMuted },
});
