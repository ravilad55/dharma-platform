import React from "react";
import { router, useLocalSearchParams } from "expo-router";

import type { CustomerAddress } from "../../src/api/addresses";
import { AddressForm } from "../../src/features/addresses/AddressForm";
import { useSaveAddress } from "../../src/features/addresses/useAddressChanges";
import { foodCheckoutRoute } from "../../src/features/food/foodRoutes";
import { useFoodAddressStore } from "../../src/features/food/order/foodAddress";
import { useOrderReviewStore } from "../../src/features/orders/orderReviewStore";

/** A new address. Where it leads depends on where the customer came from; without a word about that, it is for the checkout. */
export default function AddressCreateScreen() {
  const { from } = useLocalSearchParams<{ from?: string }>();
  const setSelectedAddressId = useOrderReviewStore((state) => state.setSelectedAddressId);

  const handleSaved = (address: CustomerAddress) => {
    if (from === "addresses") {
      router.back();
      return;
    }
    if (from === "food") {
      useFoodAddressStore.getState().choose(address.id);
      router.dismissTo(foodCheckoutRoute);
      return;
    }
    setSelectedAddressId(address.id);
    router.dismissTo(from === "home" ? "/(protected)/home" : "/(protected)/order-review");
  };
  const { saving, errorMessage, save } = useSaveAddress(null, handleSaved);

  return <AddressForm title="Add Address" testID="address-create-form" saving={saving} errorMessage={errorMessage} onSave={save} />;
}
