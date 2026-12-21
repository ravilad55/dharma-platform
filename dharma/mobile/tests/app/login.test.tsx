import React from "react";
import { fireEvent, render, waitFor } from "@testing-library/react-native";

import LoginScreen from "../../app/(public)/login";
import { useAuthStore } from "../../src/auth/store";
import { router } from "expo-router";

jest.mock("expo-router", () => ({
  router: {
    push: jest.fn(),
    replace: jest.fn(),
  },
}));

jest.mock("expo-secure-store", () => ({
  isAvailableAsync: jest.fn().mockResolvedValue(true),
  getItemAsync: jest.fn(),
  setItemAsync: jest.fn(),
  deleteItemAsync: jest.fn(),
}));

describe("Dharma Login Screen (Screen #4)", () => {
  beforeEach(() => {
    jest.clearAllMocks();
    useAuthStore.setState({
      status: "unauthenticated",
      user: null,
      challenge: null,
      phoneNumber: "",
    });
  });

  it("asks only for the mobile number", async () => {
    const screen = await render(<LoginScreen />);
    expect(screen.getByLabelText("Dharma")).toBeTruthy();
    expect(screen.getByText("Login or Sign Up")).toBeTruthy();
    expect(screen.getByText("Mobile Number")).toBeTruthy();
    expect(screen.getByText("+91")).toBeTruthy();
    expect(screen.getByPlaceholderText("Enter mobile number")).toBeTruthy();
    expect(screen.getByText("Continue with OTP")).toBeTruthy();
    expect(screen.getByText(/Your account is created when you verify/)).toBeTruthy();
  });

  it("offers nothing that the server does not support", async () => {
    const screen = await render(<LoginScreen />);
    expect(screen.queryByPlaceholderText(/password/i)).toBeNull();
    for (const text of ["Login", "Remember me", "Forgot Password?", "Sign Up"]) expect(screen.queryByText(text)).toBeNull();
  });

  it("validates empty phone number when attempting Continue with OTP", async () => {
    const screen = await render(<LoginScreen />);
    const otpButton = screen.getByTestId("otp-button");

    await fireEvent.press(otpButton);

    expect(screen.getByText("Please enter your mobile number.")).toBeTruthy();
    expect(router.push).not.toHaveBeenCalled();
  });

  it("validates invalid 5-digit phone number", async () => {
    const screen = await render(<LoginScreen />);
    const phoneInput = screen.getByPlaceholderText("Enter mobile number");
    const otpButton = screen.getByTestId("otp-button");

    await fireEvent.changeText(phoneInput, "12345");
    await fireEvent.press(otpButton);

    expect(screen.getByText("Please enter a valid 10-digit mobile number.")).toBeTruthy();
    expect(router.push).not.toHaveBeenCalled();
  });

  it("successfully requests OTP and navigates to verify-otp with valid phone", async () => {
    const mockRequestOtp = jest.fn().mockResolvedValue({ challengeId: "chal-123" });
    useAuthStore.setState({ requestOtp: mockRequestOtp });

    const screen = await render(<LoginScreen />);
    const phoneInput = screen.getByPlaceholderText("Enter mobile number");
    const otpButton = screen.getByTestId("otp-button");

    await fireEvent.changeText(phoneInput, "9876543210");
    await fireEvent.press(otpButton);

    await waitFor(() => {
      expect(mockRequestOtp).toHaveBeenCalledWith("+919876543210", "customer-mobile-device");
      expect(router.push).toHaveBeenCalledWith({
        pathname: "/(public)/verify-otp",
        params: { challengeId: "chal-123" },
      });
    });
  });

  it("shows error banner when OTP request fails", async () => {
    const mockRequestOtp = jest.fn().mockRejectedValue({
      isAxiosError: true,
      response: {
        status: 429,
        data: {
          title: "Too many OTP requests. Please wait before trying again.",
          status: 429,
        },
      },
    });
    useAuthStore.setState({ requestOtp: mockRequestOtp });

    const screen = await render(<LoginScreen />);
    const phoneInput = screen.getByPlaceholderText("Enter mobile number");
    const otpButton = screen.getByTestId("otp-button");

    await fireEvent.changeText(phoneInput, "9876543210");
    await fireEvent.press(otpButton);

    await waitFor(() => {
      expect(
        screen.getByText("Too many OTP requests. Please wait before trying again.")
      ).toBeTruthy();
    });
  });
});
