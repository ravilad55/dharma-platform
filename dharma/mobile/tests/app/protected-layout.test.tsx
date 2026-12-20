import React from "react";
import { act, render } from "@testing-library/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";

import ProtectedLayout from "../../app/(protected)/_layout";
import { useAuthStore } from "../../src/auth/store";

jest.mock("expo-router", () => {
  const { Text } = jest.requireActual("react-native");
  function Stack() {
    return <Text>screens</Text>;
  }
  Stack.Screen = function Screen() {
    return null;
  };
  return { Stack, Redirect: ({ href }: { href: string }) => <Text>{`redirect ${href}`}</Text> };
});

const bootstrap = jest.fn();
const show = () => render(<QueryClientProvider client={new QueryClient()}><ProtectedLayout /></QueryClientProvider>);
beforeEach(() => {
  jest.clearAllMocks();
  useAuthStore.setState({ bootstrap });
});

describe("Protected layout", () => {
  it("restores the session once before a directly opened screen is shown", async () => {
    useAuthStore.setState({ status: "bootstrapping", user: null });
    const screen = await show();
    expect(bootstrap).toHaveBeenCalledTimes(1);
    expect(screen.queryByText("screens")).toBeNull();
    await act(async () => useAuthStore.setState({ status: "authenticated", user: { id: "u", scope: "CUSTOMER", sessionId: "s" } }));
    expect(screen.getByText("screens")).toBeTruthy();
    expect(bootstrap).toHaveBeenCalledTimes(1);
  });

  it("does not restore it again after the normal start, and sends a signed-out customer to the login", async () => {
    useAuthStore.setState({ status: "authenticated", user: { id: "u", scope: "CUSTOMER", sessionId: "s" } });
    const screen = await show();
    expect(screen.getByText("screens")).toBeTruthy();
    await act(async () => useAuthStore.setState({ status: "unauthenticated", user: null }));
    expect(screen.getByText("redirect /(public)/login")).toBeTruthy();
    expect(bootstrap).not.toHaveBeenCalled();
  });
});
