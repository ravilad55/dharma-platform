import React from "react";
import { KeyboardAvoidingView, Modal, Pressable, ScrollView, StyleSheet, Text, View } from "react-native";
import { useSafeAreaInsets } from "react-native-safe-area-context";

import { borderRadius, colors, LineIcon, spacing, typography } from "../../design-system";

type BottomSheetProps = { title: string; onClose: () => void; testID?: string; children: React.ReactNode; footer: React.ReactNode };

/** Over the lower part of the screen. The back button of the phone, the cross and a tap beside it close it. */
export function BottomSheet({ title, onClose, testID, children, footer }: BottomSheetProps) {
  const insets = useSafeAreaInsets();
  return (
    <Modal visible transparent animationType="slide" statusBarTranslucent navigationBarTranslucent onRequestClose={onClose}>
      <KeyboardAvoidingView style={styles.fill} behavior="padding">
        {/* The cross says the same to screen readers. */}
        <Pressable style={styles.backdrop} onPress={onClose} accessible={false} importantForAccessibility="no" testID="sheet-backdrop" />
        <View style={[styles.sheet, { paddingBottom: Math.max(insets.bottom, spacing.md) }]} testID={testID} accessibilityViewIsModal>
          <View style={styles.head}>
            <Text style={styles.title} accessibilityRole="header">{title}</Text>
            <Pressable accessibilityRole="button" accessibilityLabel="Close" onPress={onClose} style={styles.close}>
              <LineIcon name="close" size={22} />
            </Pressable>
          </View>
          <ScrollView style={styles.scroll} contentContainerStyle={styles.content} bounces={false} keyboardShouldPersistTaps="handled">{children}</ScrollView>
          <View style={styles.footer}>{footer}</View>
        </View>
      </KeyboardAvoidingView>
    </Modal>
  );
}

const styles = StyleSheet.create({
  fill: { flex: 1, justifyContent: "flex-end" },
  backdrop: { position: "absolute", top: 0, right: 0, bottom: 0, left: 0, backgroundColor: "rgba(37, 37, 37, 0.55)" },
  sheet: { width: "100%", maxWidth: 560, maxHeight: "88%", alignSelf: "center", paddingTop: spacing.sm, borderTopLeftRadius: borderRadius.xl, borderTopRightRadius: borderRadius.xl, backgroundColor: colors.white },
  head: { flexDirection: "row", alignItems: "center", paddingLeft: spacing.md, paddingRight: spacing.sm },
  title: { ...typography.heading, flex: 1, color: colors.text },
  close: { width: 44, height: 44, alignItems: "center", justifyContent: "center" },
  scroll: { flexGrow: 0, flexShrink: 1 },
  content: { gap: spacing.md, paddingHorizontal: spacing.md, paddingVertical: spacing.sm },
  footer: { gap: 12, paddingHorizontal: spacing.md, paddingTop: spacing.sm },
});
