import { useEffect } from "react";
import { useQuery } from "@tanstack/react-query";
import { create } from "zustand";

import { getAddresses } from "../../api/addresses";
import { useAuthStore } from "../../auth/store";
import { selectPreferredAddress } from "../orders/orderReview";
import { useOrderReviewStore } from "../orders/orderReviewStore";
import { readStoredPin, writeStoredPin } from "./pinStorage";

export const PIN_RULE = "A PIN code has 6 digits and does not start with 0.";
export const isPin = (text: string | null | undefined): text is string => /^[1-9][0-9]{5}$/.test(text ?? "");

type FoodPinState = {
  /** Typed by the customer, for food only. Null: the one of the selected address counts. */
  typedPin: string | null;
  /** Whether the device has been asked. */
  restored: boolean;
  restore: () => Promise<void>;
  choose: (pin: string | null) => void;
};

/** One after the other: removing it at sign-out must not be overtaken by an earlier saving. */
let storage: Promise<unknown> = Promise.resolve();
function inOrder<T>(action: () => Promise<T>): Promise<T> {
  const result = storage.then(action);
  storage = result.catch(() => undefined);
  return result;
}
/** Changes with every end of a session. What was read before belongs to somebody else. */
let session = 0;

export const useFoodPinStore = create<FoodPinState>((set, get) => ({
  typedPin: null,
  restored: false,
  restore: async () => {
    if (get().restored) return;
    const current = session;
    const stored = await inOrder(readStoredPin).catch(() => null);
    if (current === session && !get().restored) set({ typedPin: isPin(stored) ? stored : null, restored: true });
  },
  choose: (pin) => {
    set({ typedPin: pin, restored: true });
    // If the device cannot keep it, it still counts until the app ends.
    void inOrder(() => writeStoredPin(pin)).catch(() => undefined);
  },
}));

// Signed out, or the server has ended the session. app/_layout.tsx loads this file at the start.
useAuthStore.subscribe((state, before) => {
  if (state.status !== "unauthenticated" || before.status === "unauthenticated") return;
  session++;
  useFoodPinStore.setState({ typedPin: null, restored: false });
  void inOrder(() => writeStoredPin(null)).catch(() => undefined);
});

/** The PIN code that food is shown for: the typed one, otherwise the one of the address that is selected on Home. */
export function useFoodPin() {
  const { typedPin, restored, restore, choose } = useFoodPinStore();
  const signedIn = useAuthStore((state) => state.status === "authenticated");
  const selectedAddressId = useOrderReviewStore((state) => state.selectedAddressId);
  const addresses = useQuery({ queryKey: ["addresses"], queryFn: getAddresses, enabled: signedIn });

  useEffect(() => {
    if (signedIn && !restored) void restore();
  }, [signedIn, restored, restore]);

  const address = selectPreferredAddress(addresses.data ?? [], selectedAddressId);
  const written = address?.postalCode?.replace(/\s/g, "");
  const addressPin = isPin(written) ? written : null;
  // Without an answer about the addresses food can be browsed anyway.
  const addressesSettled = addresses.data !== undefined || addresses.failureCount > 0 || addresses.isError || addresses.fetchStatus === "paused";
  return {
    pin: typedPin ?? addressPin,
    typed: typedPin !== null,
    addressPin,
    addressLabel: address?.label ?? null,
    /** Before that, a list would be loaded for the wrong PIN code. */
    ready: restored && (typedPin !== null || addressesSettled),
    choose,
  };
}
