import * as SecureStore from "expo-secure-store";
import { Platform } from "react-native";

const key = "dharma.food-pin";

/** The same storage as for the session (auth/storage.ts). It holds the six digits and nothing else. */
const usesSecureStore = async () => Platform.OS !== "web" && (await SecureStore.isAvailableAsync());
const webStorage = () => (typeof window === "undefined" ? undefined : window.localStorage);

export async function readStoredPin(): Promise<string | null> {
  return (await usesSecureStore()) ? SecureStore.getItemAsync(key) : webStorage()?.getItem(key) ?? null;
}

/** Null removes it. */
export async function writeStoredPin(pin: string | null): Promise<void> {
  if (await usesSecureStore()) return pin ? SecureStore.setItemAsync(key, pin) : SecureStore.deleteItemAsync(key);
  if (pin) webStorage()?.setItem(key, pin);
  else webStorage()?.removeItem(key);
}
