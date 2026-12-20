import { useEffect } from "react";
import { create } from "zustand";

import { getErrorCode, getProblemItems, type ProblemItem } from "../../api/errors";
import { cancelOrder, createOrder, type OrderCreated } from "../../api/orders";
import { useAuthStore } from "../../auth/store";
import { generateIdempotencyKey } from "../../utils/idempotencyKey";
import {
  clearCheckoutAttempt,
  readCheckoutAttempt,
  writeCheckoutAttempt,
  type CheckoutAttempt,
} from "./checkoutAttemptStorage";
import { isConclusiveRefusal } from "./orderReview";

export type CheckoutResult =
  | { kind: "created"; order: OrderCreated }
  /** Given up, and the server has settled that there is no order. */
  | { kind: "noOrder" }
  /** Refused or failed. Whether the attempt is still open is in the store. */
  | { kind: "failed"; error: unknown }
  /** Nothing was sent, or the answer belongs to a customer who is no longer signed in. */
  | { kind: "ignored" };

type CheckoutState = {
  /** The customer that everything below belongs to. */
  customerId: string | null;
  /** Whether the attempt stored on the device has been read. Nothing is sent before. */
  restore: "loading" | "ready" | "failed";
  /** An attempt whose outcome is open. It decides key and address of the next request. */
  attempt: CheckoutAttempt | null;
  submitting: boolean;
  /** Products that the last refusal named. The server decides again on every request. */
  shortages: ProblemItem[];
  restoreFor: (customerId: string) => Promise<void>;
  submit: (customerId: string, addressId: string | null) => Promise<CheckoutResult>;
  /**
   * Ends an open attempt without forgetting it: the stored request is repeated to learn which order it stands for, and
   * that order is cancelled. "created" then means that the order exists, cancelled unless the shop was faster. Until the
   * server has settled both, the attempt stays open and this can be repeated, also after a restart.
   */
  giveUp: (customerId: string) => Promise<CheckoutResult>;
};

const signedInAs = (customerId: string) => useAuthStore.getState().user?.id === customerId;

/**
 * The only way to place an order (doc 28-C §7.3). The key is stored on the device
 * with the customer and the address before the request is sent, and is used for
 * every repetition until the server's answer settles whether an order exists.
 */
export const useCheckoutStore = create<CheckoutState>((set, get) => ({
  customerId: null,
  restore: "loading",
  attempt: null,
  submitting: false,
  shortages: [],

  restoreFor: async (customerId) => {
    if (get().customerId === customerId && get().restore !== "failed") return;
    set({ customerId, restore: "loading", attempt: null, submitting: false, shortages: [] });
    let result: Pick<CheckoutState, "restore" | "attempt">;
    try {
      result = { restore: "ready", attempt: await readCheckoutAttempt(customerId) };
    } catch {
      result = { restore: "failed", attempt: null };
    }
    if (get().customerId === customerId && get().restore === "loading") set(result);
  },

  submit: (customerId, addressId) => run(customerId, addressId, false),
  giveUp: (customerId) => run(customerId, null, true),
}));

async function run(customerId: string, addressId: string | null, giveUp: boolean): Promise<CheckoutResult> {
  const { getState: get, setState: set } = useCheckoutStore;
  const before = get();
  if (before.submitting || before.restore !== "ready" || before.customerId !== customerId || !signedInAs(customerId)) return { kind: "ignored" };
  const open = before.attempt;
  if (!open && !addressId) return { kind: "ignored" };
  // Set in the same step as the check, so a second tap finds it.
  set({ submitting: true, shortages: [] });

  const attempt: CheckoutAttempt = open ?? { customerId, addressId: addressId!, idempotencyKey: generateIdempotencyKey(), state: "sending" };
  if (!open) {
    let failure: CheckoutResult | null = null;
    try {
      await writeCheckoutAttempt(attempt);
      if (!signedInAs(customerId)) failure = { kind: "ignored" };
    } catch (error) {
      failure = { kind: "failed", error };
    }
    if (failure) {
      // Never sent, so nothing has to be remembered.
      await clearCheckoutAttempt(customerId).catch(() => undefined);
      if (get().customerId === customerId) set({ submitting: false });
      return failure;
    }
    if (get().customerId === customerId) set({ attempt });
  }

  // Another customer may have signed in meanwhile; then only the stored record is updated. If this customer then came
  // back, the store restored the record and may already have moved on. A late answer must not touch what followed.
  const superseded = () => get().customerId === customerId && get().attempt?.idempotencyKey !== attempt.idempotencyKey;
  const update = (changes: Partial<CheckoutState>) => {
    if (get().customerId === customerId && !superseded()) set(changes);
  };
  // If the record stays although the matter is settled, the next attempt overwrites it. Found after a restart, it gives the same answer again.
  const settle = async () => {
    if (!superseded()) await clearCheckoutAttempt(customerId).catch(() => undefined);
  };

  try {
    const order = await createOrder({ addressId: attempt.addressId }, attempt.idempotencyKey);
    // Anything else did not come from the order service, for example the page of a Wi-Fi login.
    if (!order?.id) throw new Error("We couldn't confirm your order. Please try again.");
    // The key belongs to the attempt, so a repetition is the same cancellation.
    if (giveUp) {
      await cancelOrder(order.id, `give-up-${attempt.idempotencyKey}`).catch((error: unknown) => {
        // Refused for good, for example because the shop has confirmed the order. It stays, and the customer sees it.
        if (!isConclusiveRefusal(error)) throw error;
      });
    }
    await settle();
    update({ attempt: null, submitting: false });
    return signedInAs(customerId) ? { kind: "created", order } : { kind: "ignored" };
  } catch (error) {
    if (isConclusiveRefusal(error)) {
      await settle();
      update({ attempt: null, submitting: false, shortages: giveUp ? [] : getProblemItems(error) });
      if (giveUp && signedInAs(customerId) && getErrorCode(error) !== "idempotency_conflict") return { kind: "noOrder" };
    } else {
      const unconfirmed: CheckoutAttempt = { ...attempt, state: "unconfirmed" };
      // The record is stored already; only its state changes.
      if (attempt.state !== "unconfirmed" && !superseded()) await writeCheckoutAttempt(unconfirmed).catch(() => undefined);
      update({ attempt: unconfirmed, submitting: false });
    }
    return signedInAs(customerId) ? { kind: "failed", error } : { kind: "ignored" };
  }
}

/** The checkout of the signed-in customer. Reads the stored attempt when a screen first needs it. */
export function useCheckout() {
  const customerId = useAuthStore((state) => state.user?.id ?? null);
  const checkout = useCheckoutStore();
  const { restoreFor } = checkout;

  useEffect(() => {
    if (customerId) void restoreFor(customerId);
  }, [customerId, restoreFor]);

  const current = customerId !== null && checkout.customerId === customerId;
  const attempt = current ? checkout.attempt : null;
  const submitting = current && checkout.submitting;
  const ready = current && checkout.restore === "ready";
  return {
    customerId,
    attempt,
    submitting,
    ready,
    restoreFailed: current && checkout.restore === "failed",
    shortages: current ? checkout.shortages : [],
    /** The cart and the address belong to an order that may exist, so neither may change. */
    locked: customerId !== null && (!ready || submitting || attempt !== null),
    submit: checkout.submit,
    giveUp: checkout.giveUp,
    retryRestore: () => (customerId ? restoreFor(customerId) : Promise.resolve()),
  };
}
