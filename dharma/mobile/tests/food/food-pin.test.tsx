import React from "react";
import { Text } from "react-native";
import { act, fireEvent, waitFor } from "@testing-library/react-native";

import { useAuthStore } from "../../src/auth/store";
import { useFoodPin, useFoodPinStore } from "../../src/features/food/pinStore";
import { PinSheet } from "../../src/features/food/PinSheet";
import { useOrderReviewStore } from "../../src/features/orders/orderReviewStore";
import { address, endSession, FakeServer, show, startSession } from "./foodKit";
import { mockDevice } from "./mocks";

jest.mock("expo-router", () => jest.requireActual("./mocks").routerModule);
jest.mock("expo-secure-store", () => jest.requireActual("./mocks").secureStoreModule);
jest.mock("react-native-safe-area-context", () => jest.requireActual("./mocks").safeAreaModule);

const KEY = "dharma.food-pin";
let server: FakeServer;
const said: unknown[][] = [];

function Probe() {
  const place = useFoodPin();
  return (
    <>
      <Text testID="pin">{place.ready ? place.pin ?? "none" : "waiting"}</Text>
      <PinSheet {...place} onClose={jest.fn()} />
    </>
  );
}
const signIn = () => useAuthStore.setState({ status: "authenticated", user: { id: "u", scope: "CUSTOMER", sessionId: "s" } });
const signOut = () => useAuthStore.setState({ status: "unauthenticated", user: null });
const settle = () => act(async () => { await new Promise((resolve) => setTimeout(resolve, 20)); });

beforeEach(() => {
  mockDevice.clear();
  server = new FakeServer();
  startSession();
  useFoodPinStore.setState({ typedPin: null, restored: false });
  said.length = 0;
  for (const level of ["log", "info", "warn", "error", "debug"] as const) jest.spyOn(console, level).mockImplementation((...args) => void said.push(args));
});
afterEach(() => {
  endSession();
  // No PIN code in any log, whatever a test did.
  expect(JSON.stringify(said)).not.toMatch(/560001|411038|110011/);
  jest.restoreAllMocks();
});

describe("The food PIN code", () => {
  it("comes from the selected address and is not stored then", async () => {
    server.routes["/addresses"] = () => ({ data: [address("411038"), { ...address("110011"), id: "a2", isDefault: false }] });
    const screen = await show(<Probe />);
    await waitFor(() => expect(screen.getByTestId("pin").props.children).toBe("411038"));
    await act(async () => useOrderReviewStore.getState().setSelectedAddressId("a2"));
    expect(screen.getByTestId("pin").props.children).toBe("110011");
    expect(mockDevice.size).toBe(0);
  });

  it("can be typed, is kept as six digits only, and wins over the address until the customer goes back to it", async () => {
    server.routes["/addresses"] = () => ({ data: [address("411038")] });
    const screen = await show(<Probe />);
    await waitFor(() => expect(screen.getByTestId("pin").props.children).toBe("411038"));
    await fireEvent.changeText(screen.getByTestId("pin-input"), "560001");
    await fireEvent.press(screen.getByTestId("pin-save"));
    await settle();
    expect(screen.getByTestId("pin").props.children).toBe("560001");
    expect([...mockDevice]).toEqual([[KEY, "560001"]]);
    await fireEvent.press(screen.getByTestId("pin-from-address"));
    await settle();
    expect(screen.getByTestId("pin").props.children).toBe("411038");
    expect(mockDevice.size).toBe(0);
  });

  it.each(["", "56000", "012345"])("refuses %p with an explanation and stores nothing", async (text) => {
    const screen = await show(<Probe />);
    await settle();
    await fireEvent.changeText(screen.getByTestId("pin-input"), text);
    await fireEvent.press(screen.getByTestId("pin-save"));
    expect(screen.getByTestId("pin-error").props.children).toBe("A PIN code has 6 digits and does not start with 0.");
    expect(screen.getByTestId("pin").props.children).toBe("none");
    expect(mockDevice.size).toBe(0);
  });

  it("takes only digits, at most six", async () => {
    const screen = await show(<Probe />);
    await settle();
    await fireEvent.changeText(screen.getByTestId("pin-input"), "56 00-01x99");
    expect(screen.getByTestId("pin-input").props.value).toBe("560001");
  });

  it("is remembered after a restart, but nothing that is not a PIN code", async () => {
    mockDevice.set(KEY, "560001");
    const screen = await show(<Probe />);
    await waitFor(() => expect(screen.getByTestId("pin").props.children).toBe("560001"));
    mockDevice.set(KEY, "DROP TABLE");
    await act(async () => useFoodPinStore.setState({ typedPin: null, restored: false }));
    await settle();
    expect(screen.getByTestId("pin").props.children).toBe("none");
  });

  it("lets the customer browse if the addresses cannot be loaded", async () => {
    server.routes["/addresses"] = () => "offline";
    const screen = await show(<Probe />);
    await waitFor(() => expect(screen.getByTestId("pin").props.children).toBe("none"));
  });

  it("can be removed without an address", async () => {
    mockDevice.set(KEY, "560001");
    const screen = await show(<Probe />);
    await fireEvent.press(await screen.findByTestId("pin-remove"));
    await settle();
    expect(mockDevice.size).toBe(0);
    expect(screen.getByTestId("pin").props.children).toBe("none");
  });
});

describe("The end of a session", () => {
  it("removes the PIN code from memory and device, and the next customer does not get it", async () => {
    mockDevice.set(KEY, "560001");
    const screen = await show(<Probe />);
    await waitFor(() => expect(screen.getByTestId("pin").props.children).toBe("560001"));
    await act(async () => signOut());
    expect(useFoodPinStore.getState().typedPin).toBeNull();
    await act(async () => signIn());
    await settle();
    expect(mockDevice.has(KEY)).toBe(false);
    expect(screen.getByTestId("pin").props.children).toBe("none");
  });

  it("also removes one that is being saved or read at that moment", async () => {
    useFoodPinStore.getState().choose("560001");
    signOut();
    await settle();
    expect(mockDevice.has(KEY)).toBe(false);

    mockDevice.set(KEY, "560001");
    signIn();
    const reading = useFoodPinStore.getState().restore();
    signOut();
    signIn();
    await reading;
    await settle();
    expect(useFoodPinStore.getState().typedPin).toBeNull();
    expect(mockDevice.has(KEY)).toBe(false);
  });

  it("also counts when the stored session turns out to be over at the start of the app", async () => {
    mockDevice.set(KEY, "560001");
    useAuthStore.setState({ status: "bootstrapping", user: null });
    signOut();
    await settle();
    expect(mockDevice.has(KEY)).toBe(false);
  });

  it("does not happen while the server cannot be asked about the session", async () => {
    mockDevice.set(KEY, "560001");
    useAuthStore.setState({ status: "sessionPending" });
    await settle();
    expect(mockDevice.get(KEY)).toBe("560001");
  });
});
