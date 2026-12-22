import React from "react";
import { fireEvent, render, waitFor } from "@testing-library/react-native";
import { StyleSheet } from "react-native";
import { router } from "expo-router";

import OnboardingScreen1 from "../../app/(onboarding)/onboarding-1";
import OnboardingScreen2 from "../../app/(onboarding)/onboarding-2";
import { useAuthStore } from "../../src/auth/store";
import * as storage from "../../src/auth/storage";

jest.mock("expo-router", () => ({
  router: {
    push: jest.fn(),
    replace: jest.fn(),
  },
}));

const mockSecureStoreMemory = new Map<string, string>();

jest.mock("expo-secure-store", () => ({
  isAvailableAsync: jest.fn().mockResolvedValue(true),
  getItemAsync: jest.fn((key: string) => Promise.resolve(mockSecureStoreMemory.get(key) ?? null)),
  setItemAsync: jest.fn((key: string, value: string) => {
    mockSecureStoreMemory.set(key, value);
    return Promise.resolve();
  }),
  deleteItemAsync: jest.fn((key: string) => {
    mockSecureStoreMemory.delete(key);
    return Promise.resolve();
  }),
}));

describe("Dharma Onboarding Experience (Screens 1 and 2)", () => {
  beforeEach(() => {
    jest.clearAllMocks();
    useAuthStore.setState({
      status: "unauthenticated",
      user: null,
      challenge: null,
      phoneNumber: "",
      onboardingCompleted: false,
    });
  });

  describe("Screen 1 — Splash / Onboarding 1", () => {
    it("shows the brand, what the app is for, and both ways to go on", async () => {
      const screen = await render(<OnboardingScreen1 />);
      expect(screen.getByLabelText("Dharma")).toBeTruthy();
      expect(screen.getByText("Bring Divinity to Your Home")).toBeTruthy();
      expect(screen.getByText("Order pooja samagri for your daily pooja and special occasions.")).toBeTruthy();
      expect(screen.getByLabelText("Step 1 of 2")).toBeTruthy();
      expect(screen.getByText("Get Started")).toBeTruthy();
      expect(screen.getByText("Login")).toBeTruthy();
    });

    it("lets the photo fill a frame, so its own height cannot push the buttons off a low screen", async () => {
      const screen = await render(<OnboardingScreen1 />);
      const [photo] = screen.getByTestId("onboarding-photo").children;
      if (typeof photo === "string") throw new Error("no photo");
      expect(StyleSheet.flatten(photo.props.style)).toMatchObject({ position: "absolute", height: "100%" });
    });

    it("navigates to Screen 2 when Get Started is pressed", async () => {
      const screen = await render(<OnboardingScreen1 />);
      const getStartedButton = screen.getByTestId("onboarding-get-started-button");

      await fireEvent.press(getStartedButton);
      expect(router.push).toHaveBeenCalledWith("/(onboarding)/onboarding-2");
    });

    it("navigates directly to Login when Login link is pressed", async () => {
      const screen = await render(<OnboardingScreen1 />);
      const loginLink = screen.getByTestId("onboarding-login-link");

      await fireEvent.press(loginLink);
      expect(router.push).toHaveBeenCalledWith("/(public)/login");
    });
  });

  describe("Screen 2 — Splash / Onboarding 2", () => {
    it("lists what the app can do", async () => {
      const screen = await render(<OnboardingScreen2 />);
      for (const text of ["Find pooja samagri", "Save your addresses", "Follow your orders", "Continue"]) expect(screen.getByText(text)).toBeTruthy();
      expect(screen.getByLabelText("Step 2 of 2")).toBeTruthy();
    });

    it("promises no deferred service and nothing that is not approved", async () => {
      for (const Page of [OnboardingScreen1, OnboardingScreen2]) {
        const screen = await render(<Page />);
        for (const text of [/pandit/i, /restaurant/i, /24\/7/, /live tracking/i, /secure payment/i, /fast/i, /verified/i]) expect(screen.queryByText(text)).toBeNull();
        await screen.unmount();
      }
    });

    it("persists onboarding completion and navigates to Login when Continue is pressed", async () => {
      const setCompletedSpy = jest.fn().mockResolvedValue(undefined);
      useAuthStore.setState({ setOnboardingCompleted: setCompletedSpy });

      const screen = await render(<OnboardingScreen2 />);
      const finishButton = screen.getByTestId("onboarding-finish-button");

      await fireEvent.press(finishButton);

      await waitFor(() => {
        expect(setCompletedSpy).toHaveBeenCalledWith(true);
        expect(router.replace).toHaveBeenCalledWith("/(public)/login");
      });
    });
  });

  describe("Onboarding Storage Persistence", () => {
    it("reads and writes onboarding completion in secure storage", async () => {
      await storage.writeOnboardingCompleted(true);
      const isCompleted = await storage.readOnboardingCompleted();
      expect(isCompleted).toBe(true);

      await storage.clearOnboardingCompleted();
      const afterClear = await storage.readOnboardingCompleted();
      expect(afterClear).toBe(false);
    });
  });
});
