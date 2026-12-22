import React from "react";
import { Modal, ScrollView, StyleSheet, Text, View } from "react-native";

import { DharmaButton } from "./DharmaButton";
import { borderRadius, colors, spacing } from "./tokens";
import { typography } from "./typography";

type ConfirmDialogProps = {
  visible: boolean;
  title: string;
  message: string;
  confirmLabel: string;
  cancelLabel: string;
  onConfirm: () => void;
  onCancel: () => void;
  /** The action is running: neither button nor the back button of the phone does anything. */
  busy?: boolean;
  testID?: string;
  confirmTestID?: string;
  cancelTestID?: string;
};

/** Asks before something that cannot be undone. The back button of the phone means no. */
export function ConfirmDialog({ visible, title, message, confirmLabel, cancelLabel, onConfirm, onCancel, busy = false, testID, confirmTestID, cancelTestID }: ConfirmDialogProps) {
  if (!visible) return null;
  return (
    <Modal visible transparent animationType="fade" statusBarTranslucent navigationBarTranslucent onRequestClose={() => { if (!busy) onCancel(); }}>
      <View style={styles.backdrop}>
        <View style={styles.dialog} testID={testID} accessibilityViewIsModal>
          {/* With a very large system font the text scrolls and the buttons stay in reach. */}
          <ScrollView style={styles.scroll} bounces={false}>
            <Text style={styles.title} accessibilityRole="header">{title}</Text>
            <Text style={styles.message}>{message}</Text>
          </ScrollView>
          <View style={styles.actions}>
            <DharmaButton title={confirmLabel} testID={confirmTestID} loading={busy} onPress={onConfirm} />
            <DharmaButton title={cancelLabel} testID={cancelTestID} variant="outline" disabled={busy} onPress={onCancel} />
          </View>
        </View>
      </View>
    </Modal>
  );
}

const styles = StyleSheet.create({
  backdrop: { flex: 1, alignItems: "center", justifyContent: "center", padding: spacing.lg, backgroundColor: "rgba(37, 37, 37, 0.55)" },
  dialog: { width: "100%", maxWidth: 400, maxHeight: "90%", padding: spacing.lg, borderRadius: borderRadius.lg, backgroundColor: colors.white },
  scroll: { flexGrow: 0, flexShrink: 1 },
  title: { ...typography.heading, color: colors.text },
  message: { ...typography.body, color: colors.textMuted, marginTop: spacing.sm },
  actions: { gap: 12, marginTop: spacing.lg },
});
