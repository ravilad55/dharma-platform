import React, { useState } from "react";
import { FlatList, RefreshControl, StyleSheet, View } from "react-native";
import { router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";
import { useQuery } from "@tanstack/react-query";

import { type CustomerAddress, getAddresses } from "../../../src/api/addresses";
import { borderRadius, colors, ConfirmDialog, DharmaButton, EmptyState, ErrorState, LineIcon, Notice, Skeleton, spacing } from "../../../src/design-system";
import { AddressText, AddressTitle } from "../../../src/features/addresses/AddressText";
import { useDeleteAddress } from "../../../src/features/addresses/useAddressChanges";
import { ScreenHeader } from "../../../src/features/marketplace/ScreenHeader";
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
  const asked = addresses.data?.find((address) => address.id === askingId);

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
          ListHeaderComponent={addresses.isError ? <Notice tone="warning" testID="addresses-outdated" message="Your addresses could not be updated. Pull down to try again." /> : null}
          renderItem={({ item }) => (
            <AddressCard
              address={item}
              disabled={locked || deletingId !== null}
              deleting={deletingId === item.id}
              errorMessage={failed?.addressId === item.id ? failed.message : null}
              onAsk={() => setAskingId(item.id)}
            />
          )}
        />
        <ConfirmDialog
          visible={asked !== undefined && !locked && deletingId === null}
          title={`Delete “${asked?.label ?? ""}”?`}
          message="Orders that you have placed keep their address."
          confirmLabel="Yes, Delete"
          cancelLabel="Keep Address"
          confirmTestID={`address-delete-confirm-${asked?.id}`}
          cancelTestID={`address-delete-keep-${asked?.id}`}
          onConfirm={() => {
            setAskingId(null);
            if (asked) remove(asked.id);
          }}
          onCancel={() => setAskingId(null)}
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
  errorMessage: string | null;
  onAsk: () => void;
};

function AddressCard({ address, disabled, deleting, errorMessage, onAsk }: AddressCardProps) {
  return (
    <View style={styles.card} testID={`address-card-${address.id}`}>
      <AddressTitle label={address.label} isDefault={address.isDefault} />
      <AddressText address={address} />
      {errorMessage ? <Notice tone="error" message={errorMessage} /> : null}
      <View style={styles.actions}>
        <View style={styles.fill}>
          <DharmaButton title="Edit" accessibilityLabel={`Edit ${address.label}`} variant="outline" size="medium" disabled={disabled} onPress={() => router.push(`/(protected)/addresses/${address.id}`)} />
        </View>
        <View style={styles.fill}>
          <DharmaButton title="Delete" accessibilityLabel={`Delete ${address.label}`} variant="outline" size="medium" loading={deleting} disabled={disabled && !deleting} onPress={onAsk} />
        </View>
      </View>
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
  card: { gap: spacing.sm, padding: spacing.md, borderRadius: borderRadius.lg, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.white },
  actions: { flexDirection: "row", gap: 12, marginTop: spacing.xs },
  bottomBar: { paddingHorizontal: spacing.md, paddingVertical: 12, borderTopWidth: 1, borderTopColor: colors.border, backgroundColor: colors.white },
  skeleton: { gap: 10 },
});
