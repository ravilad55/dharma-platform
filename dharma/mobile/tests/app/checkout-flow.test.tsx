import React from "react";
import { act, fireEvent, render, waitFor } from "@testing-library/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";

import AddressCreateScreen from "../../app/(protected)/address-create";
import AddressSelectScreen from "../../app/(protected)/address-select";
import OrderReviewScreen from "../../app/(protected)/order-review";
import { useAuthStore } from "../../src/auth/store";
import { useCheckoutStore } from "../../src/features/orders/checkoutStore";
import { createdOrderKey } from "../../src/features/orders/createdOrder";
import { useOrderReviewStore } from "../../src/features/orders/orderReviewStore";

const mockRouter = { push: jest.fn(), replace: jest.fn(), back: jest.fn(), dismissTo: jest.fn() };
let mockParams: object = {};
jest.mock("expo-router", () => ({
  useLocalSearchParams: () => mockParams,
  router: {
    push: (...args: unknown[]) => mockRouter.push(...args),
    replace: (...args: unknown[]) => mockRouter.replace(...args),
    back: (...args: unknown[]) => mockRouter.back(...args),
    dismissTo: (...args: unknown[]) => mockRouter.dismissTo(...args),
  },
}));
jest.mock("react-native-safe-area-context", () => ({ SafeAreaView: ({ children }: { children: React.ReactNode }) => children }));
const mockApi = { getCart: jest.fn(), getAddresses: jest.fn(), createAddress: jest.fn(), createOrder: jest.fn(), cancelOrder: jest.fn() };
jest.mock("../../src/api/cart", () => ({ getCart: () => mockApi.getCart() }));
jest.mock("../../src/api/addresses", () => ({ getAddresses: () => mockApi.getAddresses(), createAddress: (...args: unknown[]) => mockApi.createAddress(...args) }));
jest.mock("../../src/api/orders", () => ({ createOrder: (...args: unknown[]) => mockApi.createOrder(...args), cancelOrder: (...args: unknown[]) => mockApi.cancelOrder(...args) }));
let mockKeys = 0;
jest.mock("expo-crypto", () => ({ randomUUID: () => `key-${++mockKeys}` }));
const mockStorage = new Map<string, string>();
jest.mock("expo-secure-store", () => ({
  isAvailableAsync: async () => true,
  getItemAsync: async (key: string) => mockStorage.get(key) ?? null,
  setItemAsync: async (key: string, value: string) => void mockStorage.set(key, value),
  deleteItemAsync: async (key: string) => void mockStorage.delete(key),
}));

/** The amounts do not add up on purpose: a screen that calculates would show others. */
const cart = {
  id: "cart-1", shopId: "shop-1", shopName: "Shop", currency: "INR", subtotal: 305.5, deliveryCharge: 41, serviceCharge: 12.5, total: 999.75, itemCount: 2, hasPriceChanges: false, currentSubtotal: 0, currentTotal: 0,
  items: [{ id: "a", productId: "product-a", name: "Brass Diya", imageUrl: null, quantity: 2, unitPrice: 100, subtotal: 222.22, available: true, priceChanged: false, currentUnitPrice: 100, unitPriceDifference: 0, currentSubtotal: 222.22 }],
};
const address = (id: string, isDefault: boolean) => ({
  id, label: id, contactName: `${id} person`, contactPhone: "+911234567890", addressLine1: "Flat 1", addressLine2: null, city: "Thane", state: "MH", postalCode: "400601", country: "IN",
  latitude: null, longitude: null, isDefault, createdAtUtc: "", updatedAtUtc: "",
});
const order = { id: "order-1", orderNumber: "DRM-1", status: 1, subtotal: 1, deliveryFee: 1, serviceCharge: 1, total: 999.75, currency: "INR", createdAtUtc: "2026-09-15T10:30:00Z" };
const timeout = { isAxiosError: true, message: "timeout", code: "ECONNABORTED" };
const networkError = { isAxiosError: true, message: "Network Error", code: "ERR_NETWORK" };
const storageKey = "dharma.checkout-attempt.customer-1";
const storeAttempt = () => mockStorage.set(storageKey, JSON.stringify({ customerId: "customer-1", addressId: "work", idempotencyKey: "stored-key", state: "sending" }));

let queryClient: QueryClient;
const show = (screen: React.ReactElement) => render(<QueryClientProvider client={queryClient}>{screen}</QueryClientProvider>);
const showReady = async () => {
  const screen = await show(<OrderReviewScreen />);
  await waitFor(() => expect(screen.getByTestId("place-order")).not.toBeDisabled());
  return screen;
};
/** What is left after the app was closed: only the storage of the device. */
const restart = () => {
  queryClient.clear();
  queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  useCheckoutStore.setState(useCheckoutStore.getInitialState(), true);
  useOrderReviewStore.getState().setSelectedAddressId(null);
};

beforeEach(() => {
  jest.resetAllMocks();
  mockStorage.clear();
  mockKeys = 0;
  mockParams = {};
  queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  restart();
  useAuthStore.setState({ status: "authenticated", user: { id: "customer-1", scope: "CUSTOMER", sessionId: "s" } });
  mockApi.getCart.mockResolvedValue(cart);
  mockApi.getAddresses.mockResolvedValue([address("home", true), address("work", false)]);
});
afterEach(() => queryClient.clear());

describe("placing the order", () => {
  it("shows the server's amounts and keeps the answer for the confirmation", async () => {
    mockApi.createOrder.mockResolvedValue(order);
    const screen = await showReady();
    for (const text of ["₹305.50", "₹41", "₹12.50", "₹222.22", "Total Payable"]) expect(screen.getByText(text)).toBeTruthy();
    expect(screen.getAllByText("₹999.75")).toHaveLength(2);
    expect(screen.getByTestId("bar-total")).toHaveTextContent("₹999.75");
    await fireEvent.press(screen.getByTestId("place-order"));
    await waitFor(() => expect(mockRouter.replace.mock.calls).toEqual([["/(protected)/orders/confirmation/order-1"]]));
    expect(queryClient.getQueryData(createdOrderKey("order-1"))).toEqual(order);
  });

  it("stores the key before it sends the request", async () => {
    let storedWhenSent: string | undefined;
    mockApi.createOrder.mockImplementation(async () => {
      storedWhenSent = mockStorage.get(storageKey);
      return order;
    });
    const screen = await showReady();
    await fireEvent.press(screen.getByTestId("place-order"));
    await waitFor(() => expect(mockRouter.replace).toHaveBeenCalled());
    expect(JSON.parse(storedWhenSent!)).toMatchObject({ idempotencyKey: "key-1", addressId: "home" });
  });

  it("cannot be repeated between the answer and the next screen, also if the new cart does not load", async () => {
    mockApi.createOrder.mockResolvedValue(order);
    const screen = await showReady();
    mockApi.getCart.mockReturnValue(new Promise(() => undefined));
    await fireEvent.press(screen.getByTestId("place-order"));
    await waitFor(() => expect(mockRouter.replace).toHaveBeenCalledTimes(1));
    expect(screen.getByTestId("place-order")).toBeDisabled();
    await fireEvent.press(screen.getByTestId("place-order"));
    expect(mockApi.createOrder).toHaveBeenCalledTimes(1);
    // The products that were ordered are no longer offered as a cart.
    expect(queryClient.getQueryData(["cart"])).toBeUndefined();
  });

  it.each([["a timeout", timeout], ["a lost connection", networkError], ["a server error", { isAxiosError: true, message: "x", response: { status: 503, data: { code: "order_outcome_unknown" } } }]])(
    "after %s and a restart, repeats with the same key and address and creates no second order",
    async (_, failure) => {
      useOrderReviewStore.getState().setSelectedAddressId("work");
      mockApi.createOrder.mockRejectedValueOnce(failure).mockResolvedValue(order);
      const before = await showReady();
      await fireEvent.press(before.getByTestId("place-order"));
      expect(await before.findByTestId("pending-order-notice")).toBeTruthy();
      await before.unmount();
      restart();

      const after = await show(<OrderReviewScreen />);
      expect(await after.findByText("Try Again")).toBeTruthy();
      expect(mockApi.createOrder).toHaveBeenCalledTimes(1);
      expect(after.queryByLabelText("Change Address")).toBeNull();
      await fireEvent.press(after.getByTestId("place-order"));
      await waitFor(() => expect(mockRouter.replace).toHaveBeenCalledWith("/(protected)/orders/confirmation/order-1"));
      expect(mockApi.createOrder.mock.calls).toEqual([[{ addressId: "work" }, "key-1"], [{ addressId: "work" }, "key-1"]]);
      expect(mockStorage.size).toBe(0);
    }
  );

  it("keeps the open attempt when the customer leaves the screen before the answer", async () => {
    mockApi.createOrder.mockReturnValue(new Promise(() => undefined));
    const screen = await showReady();
    await fireEvent.press(screen.getByTestId("place-order"));
    await waitFor(() => expect(mockApi.createOrder).toHaveBeenCalledTimes(1));
    await screen.unmount();
    expect(JSON.parse(mockStorage.get(storageKey)!)).toMatchObject({ idempotencyKey: "key-1" });
  });

  it("opens the cancelled order, never the confirmation, after Cancel This Order", async () => {
    storeAttempt();
    mockApi.createOrder.mockResolvedValue(order);
    mockApi.cancelOrder.mockResolvedValue(undefined);
    const screen = await show(<OrderReviewScreen />);
    await fireEvent.press(await screen.findByTestId("give-up-order"));
    await fireEvent.press(screen.getByTestId("give-up-confirm"));
    await waitFor(() => expect(mockRouter.replace.mock.calls).toEqual([["/(protected)/orders/order-1"]]));
    expect(mockApi.createOrder.mock.calls).toEqual([[{ addressId: "work" }, "stored-key"]]);
    expect(queryClient.getQueryData(createdOrderKey("order-1"))).toBeUndefined();
  });
});

describe("choosing the address", () => {
  it("marks the address that would be used, and takes another one", async () => {
    const screen = await show(<AddressSelectScreen />);
    expect(await screen.findByTestId("address-row-home")).toBeSelected();
    await waitFor(() => expect(screen.getByTestId("address-row-work")).not.toBeDisabled());
    await fireEvent.press(screen.getByTestId("address-row-work"));
    expect(useOrderReviewStore.getState().selectedAddressId).toBe("work");
    expect(mockRouter.back).toHaveBeenCalledTimes(1);
  });

  it("is not possible while the outcome of an order is open; its address stays marked", async () => {
    storeAttempt();
    const screen = await show(<AddressSelectScreen />);
    expect(await screen.findByTestId("pending-order-notice")).toBeTruthy();
    expect(await screen.findByTestId("address-row-work")).toBeSelected();
    expect(screen.getByTestId("address-row-home")).toBeDisabled();
    await fireEvent.press(screen.getByTestId("address-row-home"));
    expect(useOrderReviewStore.getState().selectedAddressId).toBeNull();
    expect(screen.queryByText("Add New Address")).toBeNull();
  });

  it("can be tried again if the addresses do not load", async () => {
    mockApi.getAddresses.mockRejectedValueOnce(networkError);
    const screen = await show(<AddressSelectScreen />);
    expect(await screen.findByTestId("addresses-error")).toBeTruthy();
    await fireEvent.press(screen.getByText("Try Again"));
    expect(await screen.findByTestId("address-row-home")).toBeTruthy();
  });
});

describe("a new address", () => {
  const fill = async (screen: Awaited<ReturnType<typeof show>>) => {
    for (const [id, text] of [["label", "Home"], ["contact-name", "Asha"], ["contact-phone", "+911234567890"], ["line-1", "Flat 1"], ["city", "Thane"], ["state", "MH"], ["postal-code", "400601"]])
      await fireEvent.changeText(screen.getByTestId(`address-${id}`), text);
  };

  it("is not sent while something is missing", async () => {
    const screen = await show(<AddressCreateScreen />);
    await fireEvent.press(screen.getByTestId("save-address"));
    expect(screen.getByText("Please enter the postal code.")).toBeTruthy();
    expect(screen.getByText("India")).toBeTruthy();
    expect(mockApi.createAddress).not.toHaveBeenCalled();
  });

  it("is created once, and can be saved again after a failure", async () => {
    let fail: (error: unknown) => void = () => undefined;
    mockApi.createAddress.mockReturnValueOnce(new Promise((_, reject) => (fail = reject))).mockResolvedValue(address("new", true));
    const screen = await show(<AddressCreateScreen />);
    await fill(screen);
    const save = screen.getByTestId("save-address");
    await fireEvent.press(save);
    await fireEvent.press(save);
    expect(mockApi.createAddress).toHaveBeenCalledTimes(1);
    await act(async () => fail(networkError));
    expect(await screen.findByTestId("address-create-error")).toBeTruthy();

    await fireEvent.press(screen.getByTestId("save-address"));
    await waitFor(() => expect(mockRouter.dismissTo).toHaveBeenCalledWith("/(protected)/order-review"));
    expect(useOrderReviewStore.getState().selectedAddressId).toBe("new");
  });
});
