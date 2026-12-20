import React from "react";
import { act, fireEvent, render, waitFor } from "@testing-library/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";

import CartScreen from "../../app/(protected)/cart";
import OrderReviewScreen from "../../app/(protected)/order-review";
import { useAuthStore } from "../../src/auth/store";
import { useCheckoutStore } from "../../src/features/orders/checkoutStore";

const mockPush = jest.fn();
const mockReplace = jest.fn();
jest.mock("expo-router", () => ({ router: { push: (...args: unknown[]) => mockPush(...args), replace: (...args: unknown[]) => mockReplace(...args), back: jest.fn() } }));
jest.mock("react-native-safe-area-context", () => ({
  SafeAreaView: ({ children }: { children: React.ReactNode }) => children,
  useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 0, left: 0 }),
}));
const mockApi = { getCart: jest.fn(), updateCartItem: jest.fn(), acceptCartItemPrice: jest.fn(), getAddresses: jest.fn(), createOrder: jest.fn() };
jest.mock("../../src/api/cart", () => ({
  getCart: () => mockApi.getCart(),
  updateCartItem: (...args: unknown[]) => mockApi.updateCartItem(...args),
  acceptCartItemPrice: (...args: unknown[]) => mockApi.acceptCartItemPrice(...args),
}));
jest.mock("../../src/api/addresses", () => ({ getAddresses: () => mockApi.getAddresses() }));
jest.mock("../../src/api/orders", () => ({ createOrder: (...args: unknown[]) => mockApi.createOrder(...args), cancelOrder: jest.fn() }));
jest.mock("expo-crypto", () => ({ randomUUID: () => "new-key" }));
const mockStorage = new Map<string, string>();
jest.mock("expo-secure-store", () => ({
  isAvailableAsync: async () => true,
  getItemAsync: async (key: string) => mockStorage.get(key) ?? null,
  setItemAsync: async (key: string, value: string) => void mockStorage.set(key, value),
  deleteItemAsync: async (key: string) => void mockStorage.delete(key),
}));

/** The amounts do not add up on purpose: a screen that calculates would show others. */
const line = (id: string, accepted: number, current: number, extra = {}) => ({
  id, productId: `product-${id}`, name: `Diya ${id}`, imageUrl: null, quantity: 3, unitPrice: accepted, subtotal: 301.11, available: true,
  priceChanged: accepted !== current, currentUnitPrice: current, unitPriceDifference: current > accepted ? 20.07 : current < accepted ? -20.07 : 0, currentSubtotal: 361.22, ...extra,
});
const cart = (...items: ReturnType<typeof line>[]) => ({
  id: "cart-1", shopId: "shop-1", shopName: "Shop", currency: "INR", subtotal: 301.11, deliveryCharge: 0, serviceCharge: 0, total: 301.11, itemCount: 3, items,
  hasPriceChanges: items.some((item) => item.priceChanged), currentSubtotal: 371.33, currentTotal: 371.33,
});
const address = { id: "home", label: "Home", contactName: "Asha", contactPhone: "+911234567890", addressLine1: "1", addressLine2: null, city: "Thane", state: "MH", postalCode: "400601", country: "IN", latitude: 0, longitude: 0, isDefault: true, createdAtUtc: "", updatedAtUtc: "" };
const refusal = (status: number, code: string) => ({ isAxiosError: true, message: "x", response: { status, data: { title: "Generic title", code } } });

let queryClient: QueryClient;
const show = (screen: React.ReactElement) => {
  queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(<QueryClientProvider client={queryClient}>{screen}</QueryClientProvider>);
};

beforeEach(() => {
  jest.resetAllMocks();
  mockStorage.clear();
  useCheckoutStore.setState(useCheckoutStore.getInitialState(), true);
  useAuthStore.setState({ status: "authenticated", user: { id: "customer-1", scope: "CUSTOMER", sessionId: "s" } });
  mockApi.getAddresses.mockResolvedValue([address]);
  mockApi.getCart.mockResolvedValue(cart(line("a", 100, 120.07)));
});
afterEach(() => queryClient.clear());

describe("a changed price in the cart", () => {
  it("shows both prices, the difference and the new totals as the server calculated them, and blocks checkout", async () => {
    const screen = await show(<CartScreen />);
    expect(await screen.findByTestId("price-change-a")).toBeTruthy();
    for (const text of ["Previous price", "₹100.00", "New price", "₹120.07", "More per unit", "₹20.07", "New total for 3", "₹361.22", "Accept ₹120.07", "Total with new prices", "₹371.33"])
      expect(screen.getByText(text)).toBeTruthy();
    expect(screen.getByText("Accept the new prices first")).toBeTruthy();
    expect(screen.getByLabelText("Proceed to Checkout")).toBeDisabled();
    await fireEvent.press(screen.getByLabelText("Proceed to Checkout"));
    expect(mockPush).not.toHaveBeenCalled();
    expect(mockApi.acceptCartItemPrice).not.toHaveBeenCalled();
  });

  it("says so when the product became cheaper", async () => {
    mockApi.getCart.mockResolvedValue(cart(line("a", 100, 79.93)));
    const screen = await show(<CartScreen />);
    expect(await screen.findByText("Less per unit")).toBeTruthy();
    expect(screen.getByText("₹20.07")).toBeTruthy();
    expect(screen.getByLabelText("Proceed to Checkout")).toBeDisabled();
  });

  it("shows nothing when the price is the same", async () => {
    mockApi.getCart.mockResolvedValue(cart(line("a", 100, 100)));
    const screen = await show(<CartScreen />);
    expect(await screen.findByText("Diya a")).toBeTruthy();
    expect(screen.queryByTestId("price-change-a")).toBeNull();
    expect(screen.queryByText("Total with new prices")).toBeNull();
    expect(screen.getByLabelText("Proceed to Checkout")).not.toBeDisabled();
  });

  it("accepts exactly the price on the screen, once, and then allows checkout", async () => {
    let answer: (value: unknown) => void = () => undefined;
    mockApi.acceptCartItemPrice.mockReturnValue(new Promise((resolve) => (answer = resolve)));
    const screen = await show(<CartScreen />);
    const button = await screen.findByTestId("accept-price-a");
    await waitFor(() => expect(button).not.toBeDisabled());
    await fireEvent.press(button);
    await waitFor(() => expect(screen.getByTestId("accept-price-a")).toBeDisabled());
    await fireEvent.press(screen.getByTestId("accept-price-a"));
    expect(mockApi.acceptCartItemPrice.mock.calls).toEqual([["a", 120.07]]);

    await act(async () => answer(cart(line("a", 120.07, 120.07))));
    await waitFor(() => expect(screen.queryByTestId("price-change-a")).toBeNull());
    expect(screen.getByLabelText("Proceed to Checkout")).not.toBeDisabled();
  });

  it("needs an acceptance for every product", async () => {
    mockApi.getCart.mockResolvedValue(cart(line("a", 100, 120.07), line("b", 100, 130)));
    mockApi.acceptCartItemPrice.mockResolvedValue(cart(line("a", 120.07, 120.07), line("b", 100, 130)));
    const screen = await show(<CartScreen />);
    const button = await screen.findByTestId("accept-price-a");
    await waitFor(() => expect(button).not.toBeDisabled());
    await fireEvent.press(button);
    await waitFor(() => expect(screen.queryByTestId("price-change-a")).toBeNull());
    expect(screen.getByTestId("price-change-b")).toBeTruthy();
    expect(screen.getByLabelText("Proceed to Checkout")).toBeDisabled();
  });

  it("loads and shows the newest price if it has changed once more, and accepts nothing by itself", async () => {
    mockApi.acceptCartItemPrice.mockRejectedValue(refusal(409, "cart_price_changed"));
    const screen = await show(<CartScreen />);
    const button = await screen.findByTestId("accept-price-a");
    await waitFor(() => expect(button).not.toBeDisabled());
    mockApi.getCart.mockResolvedValue(cart(line("a", 100, 140)));
    await fireEvent.press(button);
    expect(await screen.findByText("Accept ₹140.00")).toBeTruthy();
    expect(screen.getByText("The price has changed again. Please check the new price.")).toBeTruthy();
    expect(mockApi.acceptCartItemPrice).toHaveBeenCalledTimes(1);
    expect(screen.getByLabelText("Proceed to Checkout")).toBeDisabled();
  });

  it("keeps the old price and can repeat when there is no connection", async () => {
    mockApi.acceptCartItemPrice.mockRejectedValueOnce({ isAxiosError: true, message: "Network Error", code: "ERR_NETWORK" });
    const screen = await show(<CartScreen />);
    const button = await screen.findByTestId("accept-price-a");
    await waitFor(() => expect(button).not.toBeDisabled());
    await fireEvent.press(button);
    await waitFor(() => expect(screen.getByTestId("accept-price-a")).not.toBeDisabled());
    expect(screen.getByText("₹100.00")).toBeTruthy();
    mockApi.acceptCartItemPrice.mockResolvedValue(cart(line("a", 120.07, 120.07)));
    await fireEvent.press(screen.getByTestId("accept-price-a"));
    await waitFor(() => expect(screen.queryByTestId("price-change-a")).toBeNull());
  });

  it("does not offer it for a product that cannot be ordered", async () => {
    mockApi.getCart.mockResolvedValue(cart(line("a", 100, 120.07, { available: false })));
    const screen = await show(<CartScreen />);
    expect(await screen.findByText("Remove unavailable items")).toBeTruthy();
    expect(screen.queryByTestId("price-change-a")).toBeNull();
  });

  it("stays locked while the outcome of an order is open", async () => {
    mockStorage.set("dharma.checkout-attempt.customer-1", JSON.stringify({ customerId: "customer-1", addressId: "home", idempotencyKey: "stored-key", state: "unconfirmed" }));
    const screen = await show(<CartScreen />);
    expect(await screen.findByTestId("pending-order-notice")).toBeTruthy();
    expect(screen.getByTestId("accept-price-a")).toBeDisabled();
    await fireEvent.press(screen.getByTestId("accept-price-a"));
    expect(mockApi.acceptCartItemPrice).not.toHaveBeenCalled();
  });
});

describe("a changed price on the review screen", () => {
  it("is refused by the server, shown, accepted, and only then ordered", async () => {
    mockApi.getCart.mockResolvedValue(cart(line("a", 100, 100)));
    mockApi.createOrder.mockRejectedValueOnce(refusal(409, "cart_price_changed")).mockResolvedValue({ id: "order-1" });
    mockApi.acceptCartItemPrice.mockResolvedValue(cart(line("a", 120.07, 120.07)));
    const screen = await show(<OrderReviewScreen />);
    await waitFor(() => expect(screen.getByTestId("place-order")).not.toBeDisabled());

    // The price changes while the customer looks at the old one.
    mockApi.getCart.mockResolvedValue(cart(line("a", 100, 120.07)));
    await fireEvent.press(screen.getByTestId("place-order"));
    expect(await screen.findByTestId("price-change-a")).toBeTruthy();
    expect(screen.getByTestId("review-order-error")).toBeTruthy();
    expect(screen.getByTestId("review-price-changes")).toBeTruthy();
    expect(screen.getByTestId("place-order")).toBeDisabled();
    await fireEvent.press(screen.getByTestId("place-order"));
    expect(mockApi.createOrder).toHaveBeenCalledTimes(1);

    await fireEvent.press(screen.getByTestId("accept-price-a"));
    await waitFor(() => expect(screen.getByTestId("place-order")).not.toBeDisabled());
    expect(screen.queryByTestId("review-order-error")).toBeNull();
    expect(mockApi.createOrder).toHaveBeenCalledTimes(1);

    await fireEvent.press(screen.getByTestId("place-order"));
    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith("/(protected)/orders/confirmation/order-1"));
  });

  it("does not stop the repetition of an order that may exist already", async () => {
    mockStorage.set("dharma.checkout-attempt.customer-1", JSON.stringify({ customerId: "customer-1", addressId: "home", idempotencyKey: "stored-key", state: "unconfirmed" }));
    mockApi.createOrder.mockResolvedValue({ id: "order-1" });
    const screen = await show(<OrderReviewScreen />);
    expect(await screen.findByTestId("pending-order-notice")).toBeTruthy();
    await fireEvent.press(screen.getByTestId("place-order"));
    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith("/(protected)/orders/confirmation/order-1"));
    expect(mockApi.createOrder.mock.calls).toEqual([[{ addressId: "home" }, "stored-key"]]);
  });
});
