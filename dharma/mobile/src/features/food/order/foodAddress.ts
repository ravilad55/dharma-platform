import { create } from "zustand";

import type { CustomerAddress } from "../../../api/addresses";
import { selectPreferredAddress } from "../../orders/orderReview";

type FoodAddressState = { addressId: string | null; choose: (addressId: string | null) => void };

/** The address that was chosen in the food checkout. It changes neither the address on Home nor the checkout of Pooja Samagri. */
export const useFoodAddressStore = create<FoodAddressState>((set) => ({ addressId: null, choose: (addressId) => set({ addressId }) }));

/** The chosen one, otherwise one with the PIN code that was typed for food, otherwise the one of Home. */
export function addressForFood(addresses: CustomerAddress[], chosenId: string | null, typedPin: string | null, homeId: string | null): CustomerAddress | null {
  const chosen = addresses.find((address) => address.id === chosenId);
  if (chosen) return chosen;
  const preferred = selectPreferredAddress(addresses, homeId);
  const hasPin = (address: CustomerAddress) => address.postalCode.replace(/\s/g, "") === typedPin;
  return typedPin && preferred && !hasPin(preferred) ? (addresses.find(hasPin) ?? preferred) : preferred;
}
