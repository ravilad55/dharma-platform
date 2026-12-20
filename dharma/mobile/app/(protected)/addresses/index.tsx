import React, { useState } from "react";
import { FlatList, RefreshControl, StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";
import { useQuery } from "@tanstack/react-query";

import { type CustomerAddress, getAddresses } from "../../../src/api/addresses";
import { borderRadius, colors, DharmaButton, EmptyState, ErrorState, LineIcon, Skeleton, spacing } from "../../../src/design-system";
import { useDeleteAddress } from "../../../src/features/addresses/useAddressChanges";
import { ScreenHeader } from "../../../src/features/marketplace/ScreenHeader";
import { buildAddressLines } from "../../../src/features/orders/addressFormat";
import { useCheckout } from "../../../src/features/orders/checkoutStore";
import { PendingOrderNotice } from "../../../src/features/orders/PendingOrderNotice";

const addAddress = () => router.push("/(protected)/address-create?from=addresses");

/** The customer's address book. The address for an order is chosen in the checkout. */
export default function AddressesScreen() {
  const addresses = useQuery({ queryKey: ["addresses"], queryFn: getAddresses });
  // An order whose outcome is open may still need its address.
  const { locked } = useCheckout();
  const { deletingId, failed, remove } = useDeleteAddress();
  const [askingId, setAskingId] = useState<string | null>(null);

  const renderContent = () => {
    if (!addresses.data && addresses.isError) {
      return (
        <View style={styles.centred}>
          <ErrorState testID="addresses-error" title="Unable to load your addresses" message="Please check your connection and try again." onRetry={() => void addresses.refetch()} />
        </View>
      );
    }
    if (!addresses.data) return <AddressesSkeleton />;
    if (addresses.data.length === 0) {
      return (
        <View style={styles.centred}>
          <EmptyState testID="addresses-empty" title="No saved addresses" message="Add a delivery address so your pooja samagri can reach you." icon={<LineIcon name="pin" size={28} color={colors.primary} />} actionLabel="Add Address" onAction={addAddress} />
        </View>
      );
    }
    return (
      <>
        <FlatList
          testID="addresses-list"
          data={addresses.data}
          keyExtractor={(address) => address.id}
          contentContainerStyle={styles.list}
          showsVerticalScrollIndicator={false}
          refreshControl={<RefreshControl refreshing={addresses.isRefetching} onRefresh={() => void addresses.refetch()} colors={[colors.primary]} tintColor={colors.primary} />}
          ListHeaderComponent={addresses.isError ? <Text style={styles.warning} testID="addresses-outdated" accessibilityRole="alert">Your addresses could not be updated. Pull down to try again.</Text> : null}
          renderItem={({ item }) => (
            <AddressCard
              address={item}
              disabled={locked || deletingId !== null}
              deleting={deletingId === item.id}
              asking={askingId === item.id}
              errorMessage={failed?.addressId === item.id ? failed.message : null}
              onAsk={() => setAskingId(item.id)}
              onKeep={() => setAskingId(null)}
              onDelete={() => {
                setAskingId(null);
                remove(item.id);
              }}
            />
          )}
        />
        {locked ? null : (
          <View style={styles.bottomBar}>
            <DharmaButton title="Add New Address" onPress={addAddress} />
          </View>
        )}
      </>
    );
  };

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right", "bottom"]}>
      <ScreenHeader title="Saved Addresses" onBack={() => router.back()} />
      <View style={styles.notice}><PendingOrderNotice /></View>
      <View style={styles.fill}>{renderContent()}</View>
    </SafeAreaView>
  );
}

type AddressCardProps = {
  address: CustomerAddress;
  disabled: boolean;
  deleting: boolean;
  asking: boolean;
  errorMessage: string | null;
  onAsk: () => void;
  onKeep: () => void;
  onDelete: () => void;
};

function AddressCard({ address, disabled, deleting, asking, errorMessage, onAsk, onKeep, onDelete }: AddressCardProps) {
  const [name, ...lines] = buildAddressLines(address);
  return (
    <View style={styles.card} testID={`address-card-${address.id}`}>
      <View style={styles.titleRow}>
        <Text style={styles.label} accessibilityRole="header">{address.label}</Text>
        {address.isDefault ? <Text style={styles.badge}>Default</Text> : null}
      </View>
      <Text style={styles.name}>{name}</Text>
      {lines.map((line, index) => <Text key={index} style={styles.line}>{line}</Text>)}
      {errorMessage ? <Text style={styles.error} accessibilityRole="alert">{errorMessage}</Text> : null}
      {asking && !disabled ? (
        <View style={styles.question}>
          <Text style={styles.questionText}>Delete this address? Orders that you have placed keep their address.</Text>
          <DharmaButton title="Yes, Delete" testID={`address-delete-confirm-${address.id}`} size="medium" onPress={onDelete} />
          <DharmaButton title="Keep Address" testID={`address-delete-keep-${address.id}`} variant="outline" size="medium" onPress={onKeep} />
        </View>
      ) : (
        <View style={styles.actions}>
          <View style={styles.fill}>
            <DharmaButton title="Edit" accessibilityLabel={`Edit ${address.label}`} variant="outline" size="medium" disabled={disabled} onPress={() => router.push(`/(protected)/addresses/${address.id}`)} />
          </View>
          <View style={styles.fill}>
            <DharmaButton title="Delete" accessibilityLabel={`Delete ${address.label}`} variant="outline" size="medium" loading={deleting} disabled={disabled && !deleting} onPress={onAsk} />
          </View>
        </View>
      )}
    </View>
  );
}

function AddressesSkeleton() {
  return (
    <View testID="addresses-loading" accessibilityLabel="Loading your addresses" style={styles.list}>
      {[0, 1].map((index) => (
        <View key={index} style={[styles.card, styles.skeleton]}>
          <Skeleton width="38%" height={18} accessibilityLabel="Loading address label" />
          <Skeleton width="80%" height={14} accessibilityLabel="Loading address line" />
          <Skeleton width="60%" height={14} accessibilityLabel="Loading address line" />
        </View>
      ))}
    </View>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  fill: { flex: 1 },
  centred: { flex: 1, justifyContent: "center" },
  notice: { paddingHorizontal: spacing.md },
  list: { gap: 12, paddingHorizontal: spacing.md, paddingTop: spacing.xs, paddingBottom: spacing.md },
  card: { padding: spacing.md, borderRadius: borderRadius.lg, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.white },
  titleRow: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", gap: spacing.sm, marginBottom: spacing.xs },
  label: { flexShrink: 1, fontFamily: "Inter", color: colors.text, fontSize: 17, fontWeight: "800" },
  badge: { flexShrink: 0, fontFamily: "Inter", color: colors.saffronText, backgroundColor: colors.saffronLight, fontSize: 12, fontWeight: "700", borderRadius: borderRadius.full, overflow: "hidden", paddingHorizontal: spacing.sm, paddingVertical: 2 },
  name: { fontFamily: "Inter", color: colors.text, fontSize: 15, fontWeight: "600" },
  line: { fontFamily: "Inter", color: colors.textMuted, fontSize: 14, lineHeight: 21 },
  actions: { flexDirection: "row", gap: 12, marginTop: 12 },
  question: { gap: spacing.sm, marginTop: 12 },
  questionText: { fontFamily: "Inter", color: colors.text, fontSize: 15, lineHeight: 21, fontWeight: "600" },
  error: { marginTop: 12, padding: 12, borderRadius: borderRadius.md, overflow: "hidden", backgroundColor: colors.errorLight, color: colors.errorText, fontFamily: "Inter", fontSize: 14, fontWeight: "600" },
  warning: { padding: 12, borderRadius: borderRadius.md, overflow: "hidden", backgroundColor: colors.saffronLight, color: colors.saffronText, fontFamily: "Inter", fontSize: 14 },
  bottomBar: { paddingHorizontal: spacing.md, paddingVertical: 12, borderTopWidth: 1, borderTopColor: colors.border, backgroundColor: colors.white },
  skeleton: { gap: 10 },
});
