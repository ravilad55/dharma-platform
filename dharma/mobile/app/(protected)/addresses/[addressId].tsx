import React from "react";
import { ActivityIndicator, StyleSheet, View } from "react-native";
import { router, useLocalSearchParams } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";
import { useQuery } from "@tanstack/react-query";

import { type CustomerAddress, getAddresses } from "../../../src/api/addresses";
import { colors, ErrorState, spacing } from "../../../src/design-system";
import { AddressForm } from "../../../src/features/addresses/AddressForm";
import { useSaveAddress } from "../../../src/features/addresses/useAddressChanges";
import { ScreenHeader } from "../../../src/features/marketplace/ScreenHeader";
import { useCheckout } from "../../../src/features/orders/checkoutStore";
import { PendingOrderNotice } from "../../../src/features/orders/PendingOrderNotice";

export default function AddressEditScreen() {
  const params = useLocalSearchParams<{ addressId?: string | string[] }>();
  const addressId = Array.isArray(params.addressId) ? params.addressId[0] : params.addressId;
  const addresses = useQuery({ queryKey: ["addresses"], queryFn: getAddresses });
  // The address may belong to an order that exists already.
  const { locked } = useCheckout();
  const address = addresses.data?.find((item) => item.id === addressId);

  if (address && !locked) return <EditForm key={address.id} address={address} />;
  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right", "bottom"]}>
      <ScreenHeader title="Edit Address" onBack={() => router.back()} />
      <View style={styles.content}>
        {locked ? (
          <PendingOrderNotice />
        ) : addresses.data ? (
          <ErrorState testID="address-missing" title="Address not found" message="This address no longer exists." />
        ) : addresses.isError ? (
          <ErrorState testID="address-error" title="Unable to load this address" message="Please check your connection and try again." onRetry={() => void addresses.refetch()} />
        ) : (
          <ActivityIndicator testID="address-loading" size="large" color={colors.primary} accessibilityLabel="Loading address" />
        )}
      </View>
    </SafeAreaView>
  );
}

function EditForm({ address }: { address: CustomerAddress }) {
  const { saving, errorMessage, save } = useSaveAddress(address.id, () => router.back());
  return <AddressForm title="Edit Address" testID="address-edit-form" address={address} saving={saving} errorMessage={errorMessage} onSave={save} />;
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  content: { flex: 1, justifyContent: "center", paddingHorizontal: spacing.md },
});
