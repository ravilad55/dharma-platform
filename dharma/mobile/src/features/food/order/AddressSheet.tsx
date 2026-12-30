import React from "react";
import { Pressable, StyleSheet, View } from "react-native";

import type { CustomerAddress } from "../../../api/addresses";
import { borderRadius, colors, DharmaButton, spacing } from "../../../design-system";
import { AddressText, AddressTitle } from "../../addresses/AddressText";
import { buildAddressLines } from "../../orders/addressFormat";
import { BottomSheet } from "../BottomSheet";

type Props = { addresses: CustomerAddress[]; selectedId: string | null; onSelect: (addressId: string) => void; onAdd: () => void; onClose: () => void };

/** For this food order only. The address on Home and the checkout of Pooja Samagri stay as they are. */
export function AddressSheet({ addresses, selectedId, onSelect, onAdd, onClose }: Props) {
  return (
    <BottomSheet title="Deliver food to" testID="food-address-sheet" onClose={onClose} footer={<DharmaButton testID="food-address-add" title="Add New Address" variant="secondary" onPress={onAdd} />}>
      {addresses.map((address) => {
        const selected = address.id === selectedId;
        return (
          <Pressable key={address.id} testID={`food-address-${address.id}`} accessibilityRole="radio" accessibilityLabel={`${address.label}, ${buildAddressLines(address).join(", ")}`} accessibilityState={{ selected, checked: selected }} aria-checked={selected} onPress={() => onSelect(address.id)} style={[styles.address, selected && styles.selected]}>
            <View style={styles.texts}>
              <AddressTitle label={address.label} isDefault={address.isDefault} />
              <AddressText address={address} />
            </View>
          </Pressable>
        );
      })}
    </BottomSheet>
  );
}

const styles = StyleSheet.create({
  address: { padding: spacing.md, borderRadius: borderRadius.lg, borderWidth: 1.5, borderColor: colors.border, backgroundColor: colors.white },
  selected: { borderColor: colors.primary, backgroundColor: colors.primaryLight },
  texts: { gap: spacing.xs },
});
