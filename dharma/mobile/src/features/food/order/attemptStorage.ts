import * as SecureStore from "expo-secure-store";
import { Platform } from "react-native";

import type { FoodPaymentMethod } from "../../../api/foodOrders";

/** One request to place a food order, from before it is sent until an answer settles whether the order exists. Nothing of it ever changes. */
export type FoodOrderAttempt = { customerId: string; quoteId: string; paymentMethod: FoodPaymentMethod; key: string };

/** The device could not keep or read the attempt. The errors of the storage library can name keys, so they are not passed on. */
export class FoodOrderStorageError extends Error {}

/** One record for each customer, so another account on this device never finds it. */
const nameFor = (customerId: string) => `dharma.food-order-attempt.${customerId}`;

type Device = { get: (name: string) => Promise<string | null>; set: (name: string, value: string) => Promise<void>; remove: (name: string) => Promise<void> };

/** The same storage as for the session (auth/storage.ts), but without one this fails instead of doing nothing. */
async function withDevice<T>(action: (device: Device) => Promise<T>): Promise<T> {
  try {
    if (Platform.OS !== "web" && (await SecureStore.isAvailableAsync())) return await action({ get: SecureStore.getItemAsync, set: SecureStore.setItemAsync, remove: SecureStore.deleteItemAsync });
    const web = window.localStorage;
    return await action({ get: async (name) => web.getItem(name), set: async (name, value) => web.setItem(name, value), remove: async (name) => web.removeItem(name) });
  } catch {
    throw new FoodOrderStorageError("The food order could not be kept on this device.");
  }
}

function parse(text: string | null, customerId: string): FoodOrderAttempt | null {
  try {
    const { quoteId, paymentMethod, key, ...rest } = JSON.parse(text ?? "null") as FoodOrderAttempt;
    return rest.customerId === customerId && quoteId && key && (paymentMethod === "cod" || paymentMethod === "online") ? { customerId, quoteId, paymentMethod, key } : null;
  } catch {
    return null;
  }
}

/** Null if there is none. Throws if the device cannot say. */
export const readAttempt = (customerId: string) => withDevice(async (device) => parse(await device.get(nameFor(customerId)), customerId));

/** Returns only if the record can be read again. */
export const writeAttempt = (attempt: FoodOrderAttempt) =>
  withDevice(async (device) => {
    const [name, text] = [nameFor(attempt.customerId), JSON.stringify(attempt)];
    await device.set(name, text);
    if ((await device.get(name)) !== text) throw new Error();
  });

export const removeAttempt = (customerId: string) => withDevice((device) => device.remove(nameFor(customerId)));
