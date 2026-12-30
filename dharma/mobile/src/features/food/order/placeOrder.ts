import { useEffect } from "react";
import { create } from "zustand";

import { getErrorCode, getErrorStatus } from "../../../api/errors";
import { createFoodOrder, type FoodOrder, type FoodPaymentMethod } from "../../../api/foodOrders";
import { useAuthStore } from "../../../auth/store";
import { generateIdempotencyKey } from "../../../utils/idempotencyKey";
import { type FoodOrderAttempt, readAttempt, removeAttempt, writeAttempt } from "./attemptStorage";

export type PlaceResult =
  | { kind: "placed"; order: FoodOrder }
  /** There is no order, and this request will never make one. */
  | { kind: "refused"; error: unknown }
  /** There may be an order. The attempt stays open, and only the same request can settle it. */
  | { kind: "unclear" }
  /** Nothing was sent, because the device could not keep the attempt. */
  | { kind: "notSent" }
  /** Another request is running, or another customer is signed in now. */
  | { kind: "ignored" };

type PlacingState = {
  /** The customer that everything below belongs to. */
  customerId: string | null;
  restore: "loading" | "ready" | "failed";
  attempt: FoodOrderAttempt | null;
  sending: boolean;
};

export const useFoodPlacing = create<PlacingState>(() => ({ customerId: null, restore: "loading", attempt: null, sending: false }));

/** These say nothing about an earlier request with the same key, or ask to repeat it (doc 34). */
const openCodes = new Set(["food_order_busy", "food_order_outcome_unknown", "food_cart_busy", "food_cart_outcome_unknown"]);

/**
 * Whether the server has settled that this request has no order. It looks for an order with this key before it checks anything else, so its own
 * refusals are final. No answer, a server error, too many requests or a refusal without the server's code settle nothing.
 */
export function isFinalRefusal(error: unknown): boolean {
  const status = getErrorStatus(error) ?? 0;
  // The framework refuses a malformed request without a code, and would refuse it every time.
  if (status === 400) return true;
  const code = getErrorCode(error);
  return [403, 404, 409, 422].includes(status) && code !== undefined && !openCodes.has(code);
}

const signedInAs = (customerId: string) => useAuthStore.getState().user?.id === customerId;

async function restoreFor(customerId: string) {
  const { getState: get, setState: set } = useFoodPlacing;
  if (get().customerId === customerId && get().restore !== "failed") return;
  set({ customerId, restore: "loading", attempt: null, sending: false });
  const result = await readAttempt(customerId).then((attempt) => ({ restore: "ready" as const, attempt }), () => ({ restore: "failed" as const, attempt: null }));
  if (get().customerId === customerId && get().restore === "loading") set(result);
}

/**
 * The only way to place a food order. The key is kept on the device before the request is sent. As long as an attempt is open, exactly this request
 * is repeated, whatever is wanted now: the server then finds the same order, also after a restart of the app.
 */
async function place(customerId: string, wanted: { quoteId: string; paymentMethod: FoodPaymentMethod } | null): Promise<PlaceResult> {
  const { getState: get, setState: set } = useFoodPlacing;
  const { customerId: owner, restore, attempt: open, sending } = get();
  if (sending || restore !== "ready" || owner !== customerId || !signedInAs(customerId) || (!open && !wanted)) return { kind: "ignored" };
  // Set in the same step as the check, so a second tap finds it.
  set({ sending: true });

  const attempt = open ?? { customerId, ...wanted!, key: generateIdempotencyKey() };
  if (!open) {
    const kept = await writeAttempt(attempt).then(() => true, () => false);
    if (!kept || !signedInAs(customerId)) {
      await removeAttempt(customerId).catch(() => undefined);
      if (get().customerId === customerId) set({ sending: false });
      return { kind: kept ? "ignored" : "notSent" };
    }
    if (get().customerId === customerId) set({ attempt });
  }

  // This customer may have signed out and in again, and begun something new. A late answer must not touch that.
  const isCurrent = () => get().customerId === customerId && get().attempt?.key === attempt.key;
  const settle = async () => {
    // If the record stays on the device, the same question later has the same answer.
    if (get().customerId !== customerId || isCurrent()) await removeAttempt(customerId).catch(() => undefined);
    if (isCurrent()) set({ attempt: null, sending: false });
  };
  let result: PlaceResult;
  try {
    const order = await createFoodOrder({ quoteId: attempt.quoteId, paymentMethod: attempt.paymentMethod }, attempt.key);
    // Anything else did not come from the server, for example the page of a Wi-Fi login.
    if (!order?.id || !order.status) throw new Error("No order in the answer.");
    result = { kind: "placed", order };
  } catch (error) {
    result = isFinalRefusal(error) ? { kind: "refused", error } : { kind: "unclear" };
  }
  if (result.kind === "unclear") {
    if (isCurrent()) set({ sending: false });
  } else await settle();
  return signedInAs(customerId) ? result : { kind: "ignored" };
}

/** Placing food orders for the signed-in customer. Reads what is left of an earlier attempt when a screen first needs it. */
export function usePlaceFoodOrder() {
  const customerId = useAuthStore((state) => state.user?.id ?? null);
  const state = useFoodPlacing();
  useEffect(() => {
    if (customerId) void restoreFor(customerId);
  }, [customerId]);
  const mine = customerId !== null && state.customerId === customerId;
  return {
    restore: mine ? state.restore : ("loading" as const),
    /** An order that may exist. */
    open: mine && state.attempt !== null,
    sending: mine && state.sending,
    place: (wanted: { quoteId: string; paymentMethod: FoodPaymentMethod } | null): Promise<PlaceResult> => (customerId ? place(customerId, wanted) : Promise.resolve({ kind: "ignored" })),
    restoreAgain: () => (customerId ? restoreFor(customerId) : Promise.resolve()),
  };
}
