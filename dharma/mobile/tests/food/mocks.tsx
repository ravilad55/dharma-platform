import React from "react";

/** What the screens use of expo-router. */
export const mockRouter = { push: jest.fn(), replace: jest.fn(), navigate: jest.fn(), dismissTo: jest.fn(), back: jest.fn(), canGoBack: jest.fn(() => true) };
export const mockParams: { current: Record<string, string> } = { current: {} };
export const routerModule = {
  router: mockRouter,
  useLocalSearchParams: () => mockParams.current,
  Redirect: ({ href }: { href: unknown }) => {
    React.useEffect(() => void mockRouter.replace(href), [href]);
    return null;
  },
  useFocusEffect: (effect: () => void | (() => void)) => React.useEffect(effect, [effect]),
};
export const safeAreaModule = { SafeAreaView: ({ children }: { children: React.ReactNode }) => children, useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 0, left: 0 }) };

export const mockDevice = new Map<string, string>();
/** "read": the device refuses to say what it has. "write": it says yes and keeps nothing. */
export const mockDeviceFailure: { current: "read" | "write" | null } = { current: null };
export const cryptoModule = { randomUUID: () => jest.requireActual<typeof import("crypto")>("crypto").randomUUID() };
export const secureStoreModule = {
  isAvailableAsync: async () => true,
  getItemAsync: async (key: string) => {
    if (mockDeviceFailure.current === "read") throw new Error("The device is locked.");
    return mockDevice.get(key) ?? null;
  },
  setItemAsync: async (key: string, value: string) => {
    if (mockDeviceFailure.current !== "write") mockDevice.set(key, value);
  },
  deleteItemAsync: async (key: string) => void mockDevice.delete(key),
};
