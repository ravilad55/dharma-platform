import React from "react";
import { act, fireEvent, render, renderHook, waitFor } from "@testing-library/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";

import CartScreen from "../../app/(protected)/cart";
import type { CartItem } from "../../src/api/cart";
import { useAuthStore } from "../../src/auth/store";
import { useCartChanges } from "../../src/features/cart/useCartChanges";
import { useCheckoutStore } from "../../src/features/orders/checkoutStore";

const mockRouter = { push: jest.fn(), replace: jest.fn(), back: jest.fn() };
jest.mock("expo-router", () => ({ router: { push: (...args: unknown[]) => mockRouter.push(...args), replace: (...args: unknown[]) => mockRouter.replace(...args), back: () => mockRouter.back() } }));
jest.mock("react-native-safe-area-context", () => ({
  SafeAreaView: ({ children }: { children: React.ReactNode }) => children,
  useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 0, left: 0 }),
}));
const mockApi = { getCart: jest.fn(), updateCartItem: jest.fn(), removeCartItem: jest.fn(), clearCart: jest.fn(), acceptCartItemPrice: jest.fn() };
jest.mock("../../src/api/cart", () => ({
  getCart: () => mockApi.getCart(),
  updateCartItem: (...args: unknown[]) => mockApi.updateCartItem(...args),
  removeCartItem: (...args: unknown[]) => mockApi.removeCartItem(...args),
  clearCart: () => mockApi.clearCart(),
  acceptCartItemPrice: (...args: unknown[]) => mockApi.acceptCartItemPrice(...args),
}));
const mockStorage = new Map<string, string>();
jest.mock("expo-secure-store", () => ({
  isAvailableAsync: async () => true,
  getItemAsync: async (key: string) => mockStorage.get(key) ?? null,
  setItemAsync: async (key: string, value: string) => void mockStorage.set(key, value),
  deleteItemAsync: async (key: string) => void mockStorage.delete(key),
}));

/** The amounts do not add up on purpose: a screen that calculates would show others. */
const line = (id: string, quantity: number, extra: Partial<CartItem> = {}): CartItem => ({
  id, productId: `product-${id}`, name: `Diya ${id}`, imageUrl: null, quantity, unitPrice: 100, subtotal: 311.5 + quantity, available: true,
  priceChanged: false, currentUnitPrice: 100, unitPriceDifference: 0, currentSubtotal: 311.5 + quantity, ...extra,
});
const cart = (items: CartItem[], extra = {}) => ({
  id: "cart-1", shopId: "shop-1", shopName: "Shree Pooja Bhandar", currency: "INR", items, subtotal: 777.25, deliveryCharge: 41, serviceCharge: 12.5, total: 901.75,
  itemCount: items.reduce((sum, item) => sum + item.quantity, 0), hasPriceChanges: items.some((item) => item.priceChanged), currentSubtotal: 0, currentTotal: 0, ...extra,
});
const refusal = (status: number, code: string) => ({ isAxiosError: true, message: "x", response: { status, data: { title: "Generic title", code } } });
const timeout = { isAxiosError: true, message: "timeout", code: "ECONNABORTED" };

let queryClient: QueryClient;
const wrapper = ({ children }: { children: React.ReactNode }) => <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
const show = async () => {
  const screen = await render(<CartScreen />, { wrapper });
  await waitFor(() => expect(useCheckoutStore.getState().restore).toBe("ready"));
  return screen;
};

beforeEach(() => {
  jest.resetAllMocks();
  mockStorage.clear();
  queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  useCheckoutStore.setState(useCheckoutStore.getInitialState(), true);
  useAuthStore.setState({ status: "authenticated", user: { id: "customer-1", scope: "CUSTOMER", sessionId: "s" } });
  mockApi.getCart.mockResolvedValue(cart([line("a", 2), line("b", 1)]));
});
afterEach(() => queryClient.clear());

describe("what the cart shows", () => {
  it("has the server's shop, count, line totals, fees and total, and calculates nothing", async () => {
    const screen = await show();
    expect(await screen.findByText("Shree Pooja Bhandar")).toBeTruthy();
    expect(screen.getByText("3 items")).toBeTruthy();
    expect(screen.getByTestId("cart-line-total-a")).toHaveTextContent("₹313.50");
    for (const text of ["₹777.25", "₹41", "₹12.50", "Total Payable"]) expect(screen.getByText(text)).toBeTruthy();
    // In the summary and beside the button.
    expect(screen.getAllByText("₹901.75")).toHaveLength(2);
    expect(screen.getByTestId("bar-total")).toHaveTextContent("₹901.75");
    expect(screen.queryByText("Total with new prices")).toBeNull();
  });

  it("leads to the checkout and back to the shop", async () => {
    const screen = await show();
    await fireEvent.press(await screen.findByLabelText("Proceed to Checkout"));
    expect(mockRouter.push).toHaveBeenCalledWith("/(protected)/order-review");
    await fireEvent.press(screen.getByText("Continue Shopping"));
    expect(mockRouter.replace).toHaveBeenCalledWith("/(protected)/samagri");
  });

  it("offers the shop, and no checkout, while it is empty", async () => {
    mockApi.getCart.mockResolvedValue(cart([], { subtotal: 0, total: 0 }));
    const screen = await show();
    expect(await screen.findByText("Your cart is empty")).toBeTruthy();
    expect(screen.queryByLabelText("Proceed to Checkout")).toBeNull();
    await fireEvent.press(screen.getByText("Shop Now"));
    expect(mockRouter.replace).toHaveBeenCalledWith("/(protected)/samagri");
  });

  it("shows that it is loading, and can be loaded again after a failure", async () => {
    let fail: (error: unknown) => void = () => undefined;
    mockApi.getCart.mockReturnValue(new Promise((_, reject) => (fail = reject)));
    const screen = await show();
    expect(screen.getByTestId("cart-loading")).toBeTruthy();
    await act(async () => fail(timeout));
    expect(await screen.findByTestId("cart-error")).toBeTruthy();
    expect(screen.queryByText("Your cart is empty")).toBeNull();

    mockApi.getCart.mockResolvedValue(cart([line("a", 2)]));
    await fireEvent.press(screen.getByLabelText("Try Again"));
    expect(await screen.findByText("Diya a")).toBeTruthy();
  });

  it("keeps the products on the screen, and says so, if only the update failed", async () => {
    const screen = await show();
    await screen.findByText("Diya a");
    mockApi.getCart.mockRejectedValue(timeout);
    await act(async () => void (await queryClient.refetchQueries({ queryKey: ["cart"] })));
    expect(await screen.findByTestId("cart-outdated")).toBeTruthy();
    expect(screen.getByText("Diya a")).toBeTruthy();
  });
});

describe("changing the cart", () => {
  it("sends the new quantity and shows the cart that the server answers", async () => {
    mockApi.updateCartItem.mockResolvedValue(cart([line("a", 3), line("b", 1)], { total: 1000.01 }));
    const screen = await show();
    await fireEvent.press(await screen.findByLabelText("Increase Diya a"));
    await waitFor(() => expect(screen.getByTestId("cart-quantity-a")).toHaveTextContent("3"));
    expect(mockApi.updateCartItem.mock.calls).toEqual([["a", 3]]);
    expect(screen.getByTestId("bar-total")).toHaveTextContent("₹1,000.01");
    expect(screen.getByText("4 items")).toBeTruthy();
  });

  it("does not go below one; a product is taken out with its own button", async () => {
    mockApi.removeCartItem.mockResolvedValue(cart([line("a", 2)]));
    const screen = await show();
    expect(await screen.findByLabelText("Decrease Diya b")).toBeDisabled();
    await fireEvent.press(screen.getByLabelText("Decrease Diya b"));
    expect(mockApi.updateCartItem).not.toHaveBeenCalled();

    await fireEvent.press(screen.getByLabelText("Remove Diya b"));
    await waitFor(() => expect(screen.queryByText("Diya b")).toBeNull());
    expect(mockApi.removeCartItem.mock.calls).toEqual([["b"]]);
  });

  it("has no upper limit of its own", async () => {
    mockApi.getCart.mockResolvedValue(cart([line("a", 999)]));
    mockApi.updateCartItem.mockResolvedValue(cart([line("a", 1000)]));
    const screen = await show();
    await fireEvent.press(await screen.findByLabelText("Increase Diya a"));
    await waitFor(() => expect(mockApi.updateCartItem).toHaveBeenCalledWith("a", 1000));
  });

  it("blocks every other change and the checkout until the server has answered", async () => {
    let answer: (value: unknown) => void = () => undefined;
    mockApi.updateCartItem.mockReturnValue(new Promise((resolve) => (answer = resolve)));
    const screen = await show();
    await fireEvent.press(await screen.findByLabelText("Increase Diya a"));
    await waitFor(() => expect(screen.getByLabelText("Increase Diya b")).toBeDisabled());
    for (const label of ["Decrease Diya a", "Remove Diya a", "Remove Diya b", "Proceed to Checkout"]) expect(screen.getByLabelText(label)).toBeDisabled();
    await act(async () => answer(cart([line("a", 3), line("b", 1)])));
    await waitFor(() => expect(screen.getByLabelText("Proceed to Checkout")).not.toBeDisabled());
  });

  it("sends one request for changes in the same moment, whichever buttons they come from", async () => {
    const { result } = await renderHook(() => useCartChanges(), { wrapper });
    await waitFor(() => expect(result.current.disabled).toBe(false));
    let answer: (value: unknown) => void = () => undefined;
    mockApi.updateCartItem.mockReturnValue(new Promise((resolve) => (answer = resolve)));
    await act(async () => {
      result.current.changeQuantity(line("a", 2), 3);
      result.current.changeQuantity(line("a", 2), 3);
      result.current.remove(line("b", 1));
      result.current.acceptPrice(line("b", 1));
      result.current.clear();
    });
    expect(mockApi.updateCartItem).toHaveBeenCalledTimes(1);
    for (const other of [mockApi.removeCartItem, mockApi.acceptCartItemPrice, mockApi.clearCart]) expect(other).not.toHaveBeenCalled();

    // The next change is possible once the first one is answered.
    await act(async () => answer(cart([line("a", 3)])));
    mockApi.removeCartItem.mockResolvedValue(cart([]));
    await act(async () => result.current.remove(line("a", 3)));
    expect(mockApi.removeCartItem).toHaveBeenCalledTimes(1);
  });

  it("asks before it clears the cart", async () => {
    mockApi.clearCart.mockResolvedValue(cart([], { subtotal: 0, total: 0 }));
    const screen = await show();
    await fireEvent.press(await screen.findByLabelText("Clear cart"));
    await fireEvent.press(screen.getByTestId("clear-keep"));
    expect(screen.queryByTestId("clear-confirm")).toBeNull();
    await fireEvent.press(screen.getByLabelText("Clear cart"));
    expect(mockApi.clearCart).not.toHaveBeenCalled();
    await fireEvent.press(screen.getByTestId("clear-confirm"));
    expect(await screen.findByText("Your cart is empty")).toBeTruthy();
    expect(mockApi.clearCart).toHaveBeenCalledTimes(1);
  });

  it("loads the cart again if it is not known whether the change was saved", async () => {
    mockApi.updateCartItem.mockRejectedValue(timeout);
    const screen = await show();
    await screen.findByText("Diya a");
    mockApi.getCart.mockResolvedValue(cart([line("a", 3), line("b", 1)]));
    await fireEvent.press(screen.getByLabelText("Increase Diya a"));
    await waitFor(() => expect(screen.getByTestId("cart-quantity-a")).toHaveTextContent("3"));
    expect(mockApi.updateCartItem).toHaveBeenCalledTimes(1);
  });

  it("does not let an older cart replace the answer to a change", async () => {
    const screen = await show();
    await screen.findByText("Diya a");
    let old: (value: unknown) => void = () => undefined;
    mockApi.getCart.mockReturnValue(new Promise((resolve) => (old = resolve)));
    await act(async () => void queryClient.invalidateQueries({ queryKey: ["cart"] }));
    mockApi.updateCartItem.mockResolvedValue(cart([line("a", 3), line("b", 1)]));
    await fireEvent.press(screen.getByLabelText("Increase Diya a"));
    await waitFor(() => expect(screen.getByTestId("cart-quantity-a")).toHaveTextContent("3"));
    await act(async () => old(cart([line("a", 2), line("b", 1)])));
    await act(async () => void (await new Promise((resolve) => setTimeout(resolve, 20))));
    expect(queryClient.getQueryData<{ itemCount: number }>(["cart"])?.itemCount).toBe(4);
    expect(screen.getByTestId("cart-quantity-a")).toHaveTextContent("3");
  });

  it("explains the rule of one shop if the server refuses because of it", async () => {
    mockApi.updateCartItem.mockRejectedValue(refusal(409, "cart_shop_conflict"));
    const screen = await show();
    await fireEvent.press(await screen.findByLabelText("Increase Diya a"));
    expect(await screen.findByText("Your cart has products from another shop. Please clear your cart first.")).toBeTruthy();
    await waitFor(() => expect(mockApi.getCart).toHaveBeenCalledTimes(2));
  });
});

describe("accepting a price", () => {
  const changed = (price: number) => line("a", 2, { priceChanged: true, currentUnitPrice: price, unitPriceDifference: price - 100, currentSubtotal: 333.33 });

  it("loads the cart again after an unclear answer, and does not repeat the acceptance by itself", async () => {
    mockApi.getCart.mockResolvedValue(cart([changed(120)]));
    mockApi.acceptCartItemPrice.mockRejectedValue(timeout);
    const screen = await show();
    const accept = await screen.findByTestId("accept-price-a");
    // It was saved, but the answer was lost.
    mockApi.getCart.mockResolvedValue(cart([line("a", 2, { unitPrice: 120, currentUnitPrice: 120 })]));
    await fireEvent.press(accept);
    await waitFor(() => expect(screen.queryByTestId("price-change-a")).toBeNull());
    expect(mockApi.acceptCartItemPrice).toHaveBeenCalledTimes(1);
    expect(screen.getByLabelText("Proceed to Checkout")).not.toBeDisabled();
  });

  it("is needed again if the price changes after it was accepted", async () => {
    mockApi.getCart.mockResolvedValue(cart([changed(120)]));
    mockApi.acceptCartItemPrice.mockResolvedValue(cart([line("a", 2, { unitPrice: 120, currentUnitPrice: 120 })]));
    const screen = await show();
    await fireEvent.press(await screen.findByTestId("accept-price-a"));
    await waitFor(() => expect(screen.getByLabelText("Proceed to Checkout")).not.toBeDisabled());

    mockApi.getCart.mockResolvedValue(cart([line("a", 2, { unitPrice: 120, priceChanged: true, currentUnitPrice: 90, unitPriceDifference: -30 })]));
    await act(async () => void (await queryClient.refetchQueries({ queryKey: ["cart"] })));
    expect(await screen.findByText("Accept ₹90")).toBeTruthy();
    // Two totals are possible now, so the bar names neither.
    expect(screen.queryByTestId("bar-total")).toBeNull();
    expect(screen.getByText("The price of this product has gone down")).toBeTruthy();
    expect(screen.getByLabelText("Proceed to Checkout")).toBeDisabled();
    expect(mockApi.acceptCartItemPrice).toHaveBeenCalledTimes(1);
  });
});
