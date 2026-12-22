import React from "react";
import { fireEvent, render, waitFor } from "@testing-library/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";

import CartScreen from "../../app/(protected)/cart";
import OrderReviewScreen from "../../app/(protected)/order-review";
import SamagriScreen from "../../app/(protected)/samagri";
import { useAuthStore } from "../../src/auth/store";
import { useCheckoutStore } from "../../src/features/orders/checkoutStore";
import { useOrderReviewStore } from "../../src/features/orders/orderReviewStore";

const mockPush = jest.fn();
const mockReplace = jest.fn();
jest.mock("expo-router", () => ({
  useLocalSearchParams: () => ({}),
  router: { push: (...args: unknown[]) => mockPush(...args), replace: (...args: unknown[]) => mockReplace(...args), back: jest.fn(), dismissTo: jest.fn() },
}));
jest.mock("react-native-safe-area-context", () => ({
  SafeAreaView: ({ children }: { children: React.ReactNode }) => children,
  useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 0, left: 0 }),
}));

const mockApi = {
  getCart: jest.fn(), addCartItem: jest.fn(), updateCartItem: jest.fn(), removeCartItem: jest.fn(), clearCart: jest.fn(),
  getAddresses: jest.fn(), createOrder: jest.fn(), cancelOrder: jest.fn(),
};
jest.mock("../../src/api/cart", () => ({
  getCart: () => mockApi.getCart(),
  addCartItem: (...args: unknown[]) => mockApi.addCartItem(...args),
  updateCartItem: (...args: unknown[]) => mockApi.updateCartItem(...args),
  removeCartItem: (...args: unknown[]) => mockApi.removeCartItem(...args),
  clearCart: () => mockApi.clearCart(),
}));
jest.mock("../../src/api/addresses", () => ({ getAddresses: () => mockApi.getAddresses() }));
jest.mock("../../src/api/orders", () => ({ createOrder: (...args: unknown[]) => mockApi.createOrder(...args), cancelOrder: (...args: unknown[]) => mockApi.cancelOrder(...args) }));
jest.mock("../../src/api/catalog", () => ({
  getCategories: async () => [],
  getProducts: async () => ({ items: [{ id: "product-1", name: "Brass Diya", shortDescription: "", price: 100, currency: "INR", imageUrl: null, isAvailable: true, shopName: "Shop" }], page: 1, pageSize: 20, totalCount: 1 }),
}));
jest.mock("expo-crypto", () => ({ randomUUID: () => "new-key" }));
const mockStorage = new Map<string, string>();
const mockFault = { read: false };
jest.mock("expo-secure-store", () => ({
  isAvailableAsync: async () => true,
  getItemAsync: async (key: string) => {
    if (mockFault.read) throw new Error("cannot read");
    return mockStorage.get(key) ?? null;
  },
  setItemAsync: async (key: string, value: string) => void mockStorage.set(key, value),
  deleteItemAsync: async (key: string) => void mockStorage.delete(key),
}));

const cart = (quantity = 3) => ({
  id: "cart-1", shopId: "shop-1", shopName: "Shop", currency: "INR", subtotal: 300, deliveryCharge: 0, serviceCharge: 0, total: 300, itemCount: quantity,
  items: [{ id: "item-1", productId: "product-1", name: "Brass Diya", imageUrl: null, quantity, unitPrice: 100, subtotal: 300, available: true }],
});
const emptyCart = { ...cart(), items: [], itemCount: 0, subtotal: 0, total: 0 };
const address = (id: string, contactName: string, isDefault: boolean) => ({
  id, label: id, contactName, contactPhone: "+911234567890", addressLine1: "1", addressLine2: null, city: "Thane", state: "MH", postalCode: "400601", country: "IN",
  latitude: 0, longitude: 0, isDefault, createdAtUtc: "", updatedAtUtc: "",
});
const refusal = (status: number, code: string, extra = {}) => ({ isAxiosError: true, message: "x", response: { status, data: { title: "Generic title", code, ...extra } } });
const storeAttempt = () =>
  mockStorage.set("dharma.checkout-attempt.customer-1", JSON.stringify({ customerId: "customer-1", addressId: "work", idempotencyKey: "stored-key", state: "unconfirmed" }));

let queryClient: QueryClient;
const show = (screen: React.ReactElement) => {
  queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(<QueryClientProvider client={queryClient}>{screen}</QueryClientProvider>);
};

beforeEach(() => {
  jest.resetAllMocks();
  mockStorage.clear();
  mockFault.read = false;
  useCheckoutStore.setState(useCheckoutStore.getInitialState(), true);
  useOrderReviewStore.getState().setSelectedAddressId(null);
  useAuthStore.setState({ status: "authenticated", user: { id: "customer-1", scope: "CUSTOMER", sessionId: "s" } });
  mockApi.getCart.mockResolvedValue(cart());
  mockApi.getAddresses.mockResolvedValue([address("home", "Home Person", true), address("work", "Work Person", false)]);
});
afterEach(() => queryClient.clear());

describe("review screen with an open order", () => {
  it("after a restart, shows its address without a way to change it and repeats it", async () => {
    storeAttempt();
    mockApi.createOrder.mockResolvedValue({ id: "order-1" });
    const screen = await show(<OrderReviewScreen />);

    expect(await screen.findByText("Work Person")).toBeTruthy();
    expect(screen.getByTestId("pending-order-notice")).toBeTruthy();
    expect(screen.queryByLabelText("Change Address")).toBeNull();
    expect(mockApi.createOrder).not.toHaveBeenCalled();

    await fireEvent.press(screen.getByTestId("place-order"));
    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith("/(protected)/orders/confirmation/order-1"));
    expect(mockApi.createOrder.mock.calls).toEqual([[{ addressId: "work" }, "stored-key"]]);
    expect(mockStorage.size).toBe(0);
  });

  it("can finish it although the cart is already empty", async () => {
    storeAttempt();
    mockApi.getCart.mockResolvedValue(emptyCart);
    mockApi.createOrder.mockResolvedValue({ id: "order-1" });
    const screen = await show(<OrderReviewScreen />);

    expect(await screen.findByText("Try Again")).toBeTruthy();
    expect(screen.getByTestId("pending-order-notice")).toBeTruthy();
    await fireEvent.press(screen.getByTestId("place-order"));
    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith("/(protected)/orders/confirmation/order-1"));
  });

  it("locks the address as soon as the outcome is unknown", async () => {
    mockApi.createOrder.mockRejectedValue({ isAxiosError: true, message: "timeout of 60000ms exceeded", code: "ECONNABORTED" });
    const screen = await show(<OrderReviewScreen />);
    await waitFor(() => expect(screen.getByTestId("place-order")).not.toBeDisabled());
    expect(screen.getByLabelText("Change Address")).toBeTruthy();

    await fireEvent.press(screen.getByTestId("place-order"));

    expect(await screen.findByText("Dharma did not answer in time. Please try again.")).toBeTruthy();
    expect(screen.queryByLabelText("Change Address")).toBeNull();
    // Try Again repeats that order; the total of the cart does not belong beside it.
    expect(screen.queryByTestId("bar-total")).toBeNull();
  });

  it("offers to check again if the device cannot read it, and does not order before", async () => {
    mockFault.read = true;
    const screen = await show(<OrderReviewScreen />);
    expect(await screen.findByTestId("checkout-restore-failed")).toBeTruthy();
    expect(screen.getByTestId("place-order")).toBeDisabled();

    mockFault.read = false;
    await fireEvent.press(screen.getByText("Check Again"));
    await waitFor(() => expect(screen.getByTestId("place-order")).not.toBeDisabled());
  });
});

describe("giving up on the review screen", () => {
  it("asks first, then cancels the order and opens it", async () => {
    storeAttempt();
    mockApi.getCart.mockResolvedValue(emptyCart);
    mockApi.createOrder.mockResolvedValue({ id: "order-1" });
    mockApi.cancelOrder.mockResolvedValue(undefined);
    const screen = await show(<OrderReviewScreen />);
    await fireEvent.press(await screen.findByTestId("give-up-order"));
    await fireEvent.press(screen.getByTestId("give-up-keep"));
    await fireEvent.press(screen.getByTestId("give-up-order"));
    expect(mockApi.createOrder).not.toHaveBeenCalled();

    await fireEvent.press(screen.getByTestId("give-up-confirm"));
    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith("/(protected)/orders/order-1"));
    expect(mockApi.cancelOrder.mock.calls).toEqual([["order-1", "give-up-stored-key"]]);
    expect(mockStorage.size).toBe(0);
  });

  it("frees cart and address if there was no order", async () => {
    storeAttempt();
    mockApi.createOrder.mockRejectedValue(refusal(409, "product_unavailable"));
    const screen = await show(<OrderReviewScreen />);
    await fireEvent.press(await screen.findByTestId("give-up-order"));
    await fireEvent.press(screen.getByTestId("give-up-confirm"));
    expect(await screen.findByLabelText("Change Address")).toBeTruthy();
    expect(screen.queryByTestId("pending-order-notice")).toBeNull();
    expect(mockApi.cancelOrder).not.toHaveBeenCalled();
  });

  it("keeps everything locked while the server cannot be reached", async () => {
    storeAttempt();
    mockApi.createOrder.mockRejectedValue({ isAxiosError: true, message: "Network Error", code: "ERR_NETWORK" });
    const screen = await show(<OrderReviewScreen />);
    await fireEvent.press(await screen.findByTestId("give-up-order"));
    await fireEvent.press(screen.getByTestId("give-up-confirm"));
    expect(await screen.findByTestId("review-order-error")).toBeTruthy();
    expect(screen.getByTestId("pending-order-notice")).toBeTruthy();
    expect(mockStorage.size).toBe(1);
  });
});

describe("refusals on the review screen", () => {
  it("names the reason and marks the product that is short", async () => {
    mockApi.createOrder.mockRejectedValue(refusal(409, "insufficient_stock", { items: [{ productId: "product-1", requestedQuantity: 3, availableQuantity: 2 }] }));
    const screen = await show(<OrderReviewScreen />);
    await waitFor(() => expect(screen.getByTestId("place-order")).not.toBeDisabled());
    await fireEvent.press(screen.getByTestId("place-order"));

    expect(await screen.findByText("Some products are not available in the quantity you want. Please change your cart.")).toBeTruthy();
    expect(screen.getByText("Only 2 available")).toBeTruthy();
    expect(screen.getByLabelText("Change Address")).toBeTruthy();
    expect(mockStorage.size).toBe(0);
  });

  it("opens the orders when the key was already used", async () => {
    storeAttempt();
    mockApi.createOrder.mockRejectedValue(refusal(409, "idempotency_conflict"));
    const screen = await show(<OrderReviewScreen />);
    await screen.findByText("Work Person");
    await fireEvent.press(screen.getByTestId("place-order"));
    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith("/(protected)/orders"));
    expect(mockStorage.size).toBe(0);
  });

  it("loads the addresses again when the address is gone", async () => {
    mockApi.createOrder.mockRejectedValue(refusal(404, "address_not_found"));
    const screen = await show(<OrderReviewScreen />);
    await waitFor(() => expect(screen.getByTestId("place-order")).not.toBeDisabled());
    await fireEvent.press(screen.getByTestId("place-order"));
    expect(await screen.findByText("The delivery address is no longer available. Please choose another address.")).toBeTruthy();
    await waitFor(() => expect(mockApi.getAddresses).toHaveBeenCalledTimes(2));
  });
});

describe("cart changes", () => {
  it("are not possible on the cart screen while an order is open", async () => {
    storeAttempt();
    const screen = await show(<CartScreen />);
    expect(await screen.findByTestId("pending-order-notice")).toBeTruthy();

    for (const label of ["Increase Brass Diya", "Decrease Brass Diya", "Remove Brass Diya", "Clear cart"]) await fireEvent.press(await screen.findByLabelText(label));

    expect(mockApi.updateCartItem).not.toHaveBeenCalled();
    expect(mockApi.removeCartItem).not.toHaveBeenCalled();
    expect(mockApi.clearCart).not.toHaveBeenCalled();

    await fireEvent.press(screen.getByTestId("finish-order"));
    expect(mockPush).toHaveBeenCalledWith("/(protected)/order-review");
  });

  it("are not possible on the shop screen while an order is open", async () => {
    storeAttempt();
    mockApi.getCart.mockResolvedValue(emptyCart);
    const screen = await show(<SamagriScreen />);
    expect(await screen.findByTestId("pending-order-notice")).toBeTruthy();
    await fireEvent.press(await screen.findByLabelText("Add Brass Diya to cart"));
    expect(mockApi.addCartItem).not.toHaveBeenCalled();
  });

  it("work without an open order, and a shortage mark goes away once the quantity fits", async () => {
    mockApi.updateCartItem.mockResolvedValue(cart(2));
    const screen = await show(<CartScreen />);
    await screen.findByLabelText("Decrease Brass Diya");
    await waitFor(() => expect(useCheckoutStore.getState().restore).toBe("ready"));
    await React.act(async () => useCheckoutStore.setState({ shortages: [{ productId: "product-1", requestedQuantity: 3, availableQuantity: 2 }] }));
    expect(screen.getByText("Only 2 available")).toBeTruthy();

    await fireEvent.press(screen.getByLabelText("Decrease Brass Diya"));
    await waitFor(() => expect(screen.queryByText("Only 2 available")).toBeNull());
    expect(mockApi.updateCartItem).toHaveBeenCalledWith("item-1", 2);
  });

  it("that the server refuses show the reason and load the cart again", async () => {
    mockApi.updateCartItem.mockRejectedValue(refusal(404, "cart_item_not_found"));
    const screen = await show(<CartScreen />);
    await screen.findByLabelText("Increase Brass Diya");
    await waitFor(() => expect(screen.getByLabelText("Increase Brass Diya")).not.toBeDisabled());
    await fireEvent.press(screen.getByLabelText("Increase Brass Diya"));
    expect(await screen.findByText("This product is no longer in your cart.")).toBeTruthy();
    await waitFor(() => expect(mockApi.getCart).toHaveBeenCalledTimes(2));
  });
});
