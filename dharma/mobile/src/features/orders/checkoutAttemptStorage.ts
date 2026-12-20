import * as SecureStore from "expo-secure-store";
import { Platform } from "react-native";

/**
 * One request to place an order, from before it is first sent until the server's
 * answer is conclusive. Its key and address never change in between.
 */
export type CheckoutAttempt = {
  customerId: string;
  addressId: string;
  idempotencyKey: string;
  /**
   * "sending": stored before the request was sent, and no answer recorded since.
   * "unconfirmed": sent, but it is not known whether an order was created.
   * After a restart both mean the same: the outcome is open.
   */
  state: "sending" | "unconfirmed";
};

/** The device could not keep or read the attempt. Its message may be shown to customers. */
export class CheckoutStorageError extends Error {
  constructor() {
    super("Your order could not be prepared on this device. Please try again.");
    this.name = "CheckoutStorageError";
  }
}

// One record per customer, so signing in with another account never finds or replaces it.
const storageKey = (customerId: string) => `dharma.checkout-attempt.${customerId}`;

type Backend = {
  get: (key: string) => Promise<string | null | undefined>;
  set: (key: string, value: string) => Promise<void>;
  remove: (key: string) => Promise<void>;
};

/** The same choice as for the session (auth/storage.ts), but without storage this fails instead of doing nothing. */
async function getBackend(): Promise<Backend> {
  if (Platform.OS !== "web" && (await SecureStore.isAvailableAsync())) {
    return { get: SecureStore.getItemAsync, set: SecureStore.setItemAsync, remove: SecureStore.deleteItemAsync };
  }
  const storage = typeof window === "undefined" ? undefined : window.localStorage;
  if (!storage) throw new CheckoutStorageError();
  return {
    get: async (key) => storage.getItem(key),
    set: async (key, value) => storage.setItem(key, value),
    remove: async (key) => storage.removeItem(key),
  };
}

/** The errors of the storage library can name keys, so they are never passed on. */
async function withBackend<T>(action: (backend: Backend) => Promise<T>): Promise<T> {
  try {
    return await action(await getBackend());
  } catch {
    throw new CheckoutStorageError();
  }
}

function parse(value: string | null | undefined, customerId: string): CheckoutAttempt | null {
  if (!value) return null;
  try {
    const record = JSON.parse(value) as Partial<CheckoutAttempt> | null;
    if (record?.customerId !== customerId || !record.addressId || !record.idempotencyKey) return null;
    return {
      customerId,
      addressId: record.addressId,
      idempotencyKey: record.idempotencyKey,
      state: record.state === "sending" ? "sending" : "unconfirmed",
    };
  } catch {
    return null;
  }
}

/** Null if there is none. Throws if the storage cannot be read, because an open attempt may then exist. */
export function readCheckoutAttempt(customerId: string): Promise<CheckoutAttempt | null> {
  return withBackend(async (backend) => parse(await backend.get(storageKey(customerId)), customerId));
}

/** Returns only after the stored record was read back and is the same. */
export function writeCheckoutAttempt(attempt: CheckoutAttempt): Promise<void> {
  return withBackend(async (backend) => {
    const key = storageKey(attempt.customerId);
    const value = JSON.stringify(attempt);
    await backend.set(key, value);
    if ((await backend.get(key)) !== value) throw new CheckoutStorageError();
  });
}

export function clearCheckoutAttempt(customerId: string): Promise<void> {
  return withBackend((backend) => backend.remove(storageKey(customerId)));
}
