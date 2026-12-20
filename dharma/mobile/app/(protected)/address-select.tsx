import React from "react";
import { FlatList, Pressable, StyleSheet, Text, View } from "react-native";
import { router, useLocalSearchParams } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";
import { useQuery } from "@tanstack/react-query";

import { getAddresses, CustomerAddress } from "../../src/api/addresses";
import { getErrorMessage } from "../../src/api/errors";
import { useAuthStore } from "../../src/auth/store";
import {
  borderRadius,
  colors,
  DharmaButton,
  EmptyState,
  ErrorState,
  MapPinIcon,
  Skeleton,
  spacing,
} from "../../src/design-system";
import { ScreenHeader } from "../../src/features/marketplace/ScreenHeader";
import { buildAddressLines } from "../../src/features/orders/addressFormat";
import { useCheckout } from "../../src/features/orders/checkoutStore";
import { selectPreferredAddress } from "../../src/features/orders/orderReview";
import { useOrderReviewStore } from "../../src/features/orders/orderReviewStore";
import { PendingOrderNotice } from "../../src/features/orders/PendingOrderNotice";

function AddressRow({ address, selected, disabled, onSelect }: { address: CustomerAddress; selected: boolean; disabled: boolean; onSelect: () => void }) {
  const lines = buildAddressLines(address);
  return (
    <Pressable
      testID={`address-row-${address.id}`}
      accessibilityRole="radio"
      accessibilityLabel={`${address.label}, ${lines.join(", ")}`}
      accessibilityState={{ selected, checked: selected, disabled }}
      aria-checked={selected}
      disabled={disabled}
      onPress={onSelect}
      style={[styles.card, selected && styles.cardSelected, disabled && !selected && styles.cardDisabled]}
    >
      <View style={[styles.radio, selected && styles.radioSelected]}>
        {selected ? <View style={styles.radioDot} /> : null}
      </View>
      <View style={styles.cardBody}>
        <View style={styles.titleRow}>
          <Text style={styles.addressLabel} numberOfLines={1}>
            {address.label}
          </Text>
          {address.isDefault ? <Text style={styles.defaultBadge}>Default</Text> : null}
        </View>
        {lines.map((line, index) => (
          <Text key={index} style={index === 0 ? styles.contactName : styles.addressLine}>
            {line}
          </Text>
        ))}
      </View>
    </Pressable>
  );
}

function AddressSkeleton() {
  return (
    <View testID="addresses-loading" style={styles.list}>
      {[0, 1].map((index) => (
        <View key={index} style={styles.card}>
          <Skeleton width="38%" height={16} accessibilityLabel="Loading address label" />
          <Skeleton width="80%" height={14} style={styles.skeletonLine} accessibilityLabel="Loading address line" />
        </View>
      ))}
    </View>
  );
}

export default function AddressSelectScreen() {
  const status = useAuthStore((state) => state.status);
  const selectedAddressId = useOrderReviewStore((state) => state.selectedAddressId);
  const setSelectedAddressId = useOrderReviewStore((state) => state.setSelectedAddressId);

  const { attempt, locked } = useCheckout();
  const fromHome = useLocalSearchParams<{ from?: string }>().from === "home";
  const addAddress = () => router.push(fromHome ? "/(protected)/address-create?from=home" : "/(protected)/address-create");

  const addressesQuery = useQuery({ queryKey: ["addresses"], queryFn: getAddresses, enabled: status === "authenticated" });

  const handleSelect = (address: CustomerAddress) => {
    // The address belongs to an order that may exist already.
    if (locked) return;
    setSelectedAddressId(address.id);
    router.back();
  };

  const renderContent = () => {
    if (addressesQuery.isPending) return <AddressSkeleton />;

    if (addressesQuery.isError) {
      return (
        <ErrorState
          testID="addresses-error"
          title="Unable to load your addresses"
          message={getErrorMessage(addressesQuery.error, "Your saved addresses could not be loaded.")}
          onRetry={() => addressesQuery.refetch()}
        />
      );
    }

    const addresses = addressesQuery.data ?? [];
    // The address that the next order would use, also when the customer has never chosen one.
    const currentId = attempt ? attempt.addressId : selectPreferredAddress(addresses, selectedAddressId)?.id;

    if (addresses.length === 0) {
      return (
        <EmptyState
          testID="addresses-empty"
          title="No saved addresses"
          message="Add a delivery address so your pooja samagri can reach you."
          icon={<MapPinIcon size={24} color={colors.primary} />}
          actionLabel="Add Address"
          onAction={addAddress}
        />
      );
    }

    return (
      <FlatList
        testID="addresses-list"
        data={addresses}
        keyExtractor={(address) => address.id}
        renderItem={({ item }) => (
          <AddressRow address={item} selected={item.id === currentId} disabled={locked} onSelect={() => handleSelect(item)} />
        )}
        contentContainerStyle={styles.list}
        showsVerticalScrollIndicator={false}
      />
    );
  };

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right", "bottom"]}>
      <View style={styles.screen}>
        <ScreenHeader title="Select Address" onBack={() => router.back()} />
        <View style={styles.notice}>
          <PendingOrderNotice onReviewScreen />
        </View>
        {renderContent()}
        {addressesQuery.data && addressesQuery.data.length > 0 && !locked ? (
          <View style={styles.bottomBar}>
            <DharmaButton title="Add New Address" variant="secondary" onPress={addAddress} />
          </View>
        ) : null}
      </View>
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  screen: { flex: 1 },
  notice: { paddingHorizontal: spacing.md },
  list: { gap: 12, paddingHorizontal: spacing.md, paddingVertical: spacing.sm },
  card: { flexDirection: "row", alignItems: "flex-start", backgroundColor: colors.cardBackground, borderRadius: borderRadius.lg, padding: spacing.md, borderWidth: 1.5, borderColor: colors.border, minHeight: 72 },
  cardSelected: { borderColor: colors.primary, backgroundColor: colors.primaryLight },
  cardDisabled: { opacity: 0.5 },
  radio: { width: 22, height: 22, borderRadius: 11, borderWidth: 1.5, borderColor: colors.textSubtle, alignItems: "center", justifyContent: "center", marginRight: 12 },
  radioSelected: { borderColor: colors.primary },
  radioDot: { width: 12, height: 12, borderRadius: 6, backgroundColor: colors.primary },
  cardBody: { flex: 1, minWidth: 0 },
  titleRow: { flexDirection: "row", alignItems: "center", gap: spacing.xs },
  addressLabel: { color: colors.text, fontSize: 16, fontWeight: "800", fontFamily: "Inter", flexShrink: 1 },
  defaultBadge: { flexShrink: 0, color: colors.saffronText, fontSize: 11, fontWeight: "700", fontFamily: "Inter", backgroundColor: colors.saffronLight, borderRadius: borderRadius.full, paddingHorizontal: spacing.sm, paddingVertical: 2, overflow: "hidden" },
  contactName: { color: colors.text, fontSize: 15, fontWeight: "600", fontFamily: "Inter", marginTop: spacing.xs },
  addressLine: { color: colors.textMuted, fontSize: 14, lineHeight: 20, fontFamily: "Inter" },
  skeletonLine: { marginTop: spacing.sm },
  bottomBar: { paddingHorizontal: spacing.md, paddingVertical: 12, borderTopWidth: 1, borderTopColor: colors.border, backgroundColor: colors.white },
});