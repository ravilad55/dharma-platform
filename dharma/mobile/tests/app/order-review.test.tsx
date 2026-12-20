import React from "react";
import { fireEvent, render, waitFor } from "@testing-library/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";

import OrderReviewScreen from "../../app/(protected)/order-review";
import { useAuthStore } from "../../src/auth/store";
import { useCheckoutStore } from "../../src/features/orders/checkoutStore";
import { useOrderReviewStore } from "../../src/features/orders/orderReviewStore";

const mockPush = jest.fn();
const mockReplace = jest.fn();
const mockBack = jest.fn();
const mockDismissTo = jest.fn();

jest.mock("expo-router", () => ({
  router: {
    push: (...args: unknown[]) => mockPush(...args),
    replace: (...args: unknown[]) => mockReplace(...args),
    back: (...args: unknown[]) => mockBack(...args),
    dismissTo: (...args: unknown[]) => mockDismissTo(...args),
  },
}));

jest.mock("react-native-safe-area-context", () => ({
  SafeAreaView: ({ children }: { children: React.ReactNode }) => children,
  useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 10, left: 0 }),
}));

const mockGetCart = jest.fn();
const mockGetAddresses = jest.fn();
const mockCreateOrder = jest.fn();
const mockRandomUUID = jest.fn();

jest.mock("../../src/api/cart", () => ({ getCart: (...args: unknown[]) => mockGetCart(...args) }));
jest.mock("../../src/api/addresses", () => ({ getAddresses: (...args: unknown[]) => mockGetAddresses(...args) }));
jest.mock("../../src/api/orders", () => ({ createOrder: (...args: unknown[]) => mockCreateOrder(...args) }));
const mockDeviceStorage = new Map<string, string>();
jest.mock("expo-secure-store", () => ({
  isAvailableAsync: async () => true,
  getItemAsync: async (key: string) => mockDeviceStorage.get(key) ?? null,
  setItemAsync: async (key: string, value: string) => void mockDeviceStorage.set(key, value),
  deleteItemAsync: async (key: string) => void mockDeviceStorage.delete(key),
}));
jest.mock("expo-crypto", () => ({ randomUUID: (...args: unknown[]) => mockRandomUUID(...args) }));

let queryClient: QueryClient;

const cartFixture = {
  id: "cart-1",
  shopId: "shop-1",
  shopName: "Dharma Store",
  currency: "INR",
  items: [
    { id: "item-1", productId: "product-1", name: "Brass Diya Set", imageUrl: null, quantity: 2, unitPrice: 399, subtotal: 798, available: true },
  ],
  subtotal: 798,
  deliveryCharge: 0,
  serviceCharge: 0,
  total: 798,
  itemCount: 2,
};

const emptyCartFixture = { ...cartFixture, items: [], itemCount: 0, subtotal: 0, total: 0 };

const unavailableCartFixture = {
  ...cartFixture,
  items: [{ id: "item-1", productId: "product-1", name: "Out of Stock Kit", imageUrl: null, quantity: 1, unitPrice: 699, subtotal: 699, available: false }],
  subtotal: 699,
  total: 699,
  itemCount: 1,
};

const homeAddress = {
  id: "addr-home",
  label: "Home",
  contactName: "Ravi Sharma",
  contactPhone: "+919876543210",
  addressLine1: "Flat 101",
  addressLine2: null,
  city: "Thane",
  state: "Maharashtra",
  postalCode: "400601",
  country: "IN",
  latitude: 19.2183,
  longitude: 72.9781,
  isDefault: true,
  createdAtUtc: "2026-09-15T10:30:00Z",
  updatedAtUtc: "2026-09-15T10:30:00Z",
};

const workAddress = { ...homeAddress, id: "addr-work", label: "Work", contactName: "Priya Sharma", isDefault: false };

const createdOrder = {
  id: "order-created-123",
  orderNumber: "DRM-ABC123",
  status: 1,
  subtotal: 798,
  deliveryFee: 0,
  serviceCharge: 0,
  total: 798,
  currency: "INR",
  createdAtUtc: "2026-09-15T10:30:00Z",
};

function seed(cart = cartFixture, addresses = [homeAddress, workAddress], key = "idem-key-1") {
  mockGetCart.mockResolvedValue(cart);
  mockGetAddresses.mockResolvedValue(addresses);
  mockRandomUUID.mockReturnValue(key);
}

function renderReview() {
  queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <OrderReviewScreen />
    </QueryClientProvider>
  );
}

function networkError() {
  return { isAxiosError: true, message: "Network Error", code: "ERR_NETWORK" };
}

const genericFailure = "We couldn't place your order. Please check the network and try again.";

function serverError(status: number) {
  return {
    isAxiosError: true,
    message: `Request failed with status code ${status}`,
    response: { status, data: { title: "NullReferenceException", detail: "secret internal stack" } },
  };
}

async function renderReadyReview() {
  const screen = await renderReview();
  await waitFor(() => expect(screen.getByTestId("place-order")).not.toBeDisabled());
  return screen;
}

describe("Order review screen", () => {
  beforeEach(() => {
    jest.resetAllMocks();
    mockDeviceStorage.clear();
    useCheckoutStore.setState(useCheckoutStore.getInitialState(), true);
    useAuthStore.setState({ status: "authenticated", user: { id: "customer-1", displayName: "Ravi", scope: "CUSTOMER", sessionId: "session-1" } });
    useOrderReviewStore.getState().setSelectedAddressId(null);
    seed();
  });

  afterEach(() => queryClient.clear());

  it("places the order for the default address and opens its confirmation", async () => {
    mockCreateOrder.mockResolvedValue(createdOrder);
    const screen = await renderReadyReview();
    expect(screen.getByText("Brass Diya Set")).toBeTruthy();
    expect(screen.getByText("Ravi Sharma")).toBeTruthy();

    await fireEvent.press(screen.getByTestId("place-order"));

    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith("/(protected)/orders/confirmation/order-created-123"));
    expect(mockCreateOrder).toHaveBeenCalledTimes(1);
    expect(mockCreateOrder).toHaveBeenCalledWith({ addressId: "addr-home" }, "idem-key-1");
    expect(screen.queryByTestId("review-order-error")).toBeNull();
  });

  it("places the order for the address the customer selected", async () => {
    useOrderReviewStore.getState().setSelectedAddressId("addr-work");
    mockCreateOrder.mockResolvedValue(createdOrder);
    const screen = await renderReadyReview();

    await fireEvent.press(screen.getByTestId("place-order"));

    await waitFor(() => expect(mockCreateOrder).toHaveBeenCalledWith({ addressId: "addr-work" }, "idem-key-1"));
    await waitFor(() => expect(useOrderReviewStore.getState().selectedAddressId).toBeNull());
  });

  it("shows a generic message for a server failure without internal details", async () => {
    mockCreateOrder.mockRejectedValue(serverError(500));
    const screen = await renderReadyReview();

    await fireEvent.press(screen.getByTestId("place-order"));

    expect(await screen.findByText(genericFailure)).toBeTruthy();
    expect(screen.queryByText(/NullReferenceException|secret internal stack|status code/)).toBeNull();
    expect(mockReplace).not.toHaveBeenCalled();
  });

  it("reuses the idempotency key when retrying after a network failure", async () => {
    mockRandomUUID.mockReturnValueOnce("first-key").mockReturnValue("second-key");
    mockCreateOrder.mockRejectedValueOnce(networkError()).mockResolvedValueOnce(createdOrder);
    const screen = await renderReadyReview();

    await fireEvent.press(screen.getByTestId("place-order"));
    expect(await screen.findByText("Unable to connect to Dharma server. Please check your network connection.")).toBeTruthy();
    await waitFor(() => expect(screen.getByTestId("place-order")).not.toBeDisabled());
    await fireEvent.press(screen.getByTestId("place-order"));

    await waitFor(() => expect(mockReplace).toHaveBeenCalledTimes(1));
    expect(mockCreateOrder.mock.calls.map((call) => call[1])).toEqual(["first-key", "first-key"]);
  });

  it("reloads the cart when the server reports that it changed", async () => {
    mockCreateOrder.mockRejectedValue(serverError(409));
    const screen = await renderReadyReview();

    await fireEvent.press(screen.getByTestId("place-order"));

    expect(await screen.findByText("Your cart has changed. Please review your cart again.")).toBeTruthy();
    await waitFor(() => expect(mockGetCart).toHaveBeenCalledTimes(2));
  });

  it("submits only once when Place Order is pressed again while in progress", async () => {
    mockCreateOrder.mockReturnValue(new Promise(() => {}));
    const screen = await renderReadyReview();
    const button = screen.getByTestId("place-order");

    await fireEvent.press(button);
    await fireEvent.press(button);
    await waitFor(() => expect(button).toBeDisabled());
    await fireEvent.press(button);

    expect(mockCreateOrder).toHaveBeenCalledTimes(1);
  });

  it("does not allow ordering while the cart has unavailable items", async () => {
    seed(unavailableCartFixture);
    const screen = await renderReview();

    expect(await screen.findByTestId("review-invalid-items")).toBeTruthy();
    await fireEvent.press(screen.getByTestId("place-order"));

    expect(screen.getByTestId("place-order")).toBeDisabled();
    expect(mockCreateOrder).not.toHaveBeenCalled();
  });

  it("shows the empty cart state and keeps ordering disabled", async () => {
    seed(emptyCartFixture);
    const screen = await renderReview();

    expect(await screen.findByTestId("review-empty-cart")).toBeTruthy();
    expect(screen.getByTestId("place-order")).toBeDisabled();
  });
});
