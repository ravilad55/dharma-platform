import React from "react";
import { act, fireEvent, render, renderHook, waitFor, within } from "@testing-library/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";

import OrdersScreen from "../../app/(protected)/orders/index";
import OrderDetailsScreen from "../../app/(protected)/orders/[orderId]";
import { useAuthStore } from "../../src/auth/store";
import { useCancelOrder } from "../../src/features/orders/useCancelOrder";

const mockRouter = { push: jest.fn(), replace: jest.fn(), back: jest.fn(), canGoBack: jest.fn() };
jest.mock("expo-router", () => ({
  Redirect: () => null,
  useLocalSearchParams: () => ({ orderId: "order-1" }),
  router: {
    push: (...args: unknown[]) => mockRouter.push(...args),
    replace: (...args: unknown[]) => mockRouter.replace(...args),
    back: () => mockRouter.back(),
    canGoBack: () => mockRouter.canGoBack(),
  },
}));
jest.mock("react-native-safe-area-context", () => ({ SafeAreaView: ({ children }: { children: React.ReactNode }) => children, useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 0, left: 0 }) }));
jest.mock("../../src/api/cart", () => ({ getCart: async () => ({ id: "c", currency: "INR", items: [], total: 0, itemCount: 0 }) }));
const mockApi = { getOrders: jest.fn(), getOrder: jest.fn(), cancelOrder: jest.fn(), getProduct: jest.fn() };
jest.mock("../../src/api/orders", () => ({
  ...jest.requireActual("../../src/api/orders"),
  getOrders: (...args: unknown[]) => mockApi.getOrders(...args),
  getOrder: (...args: unknown[]) => mockApi.getOrder(...args),
  cancelOrder: (...args: unknown[]) => mockApi.cancelOrder(...args),
}));
jest.mock("../../src/api/catalog", () => ({ getProduct: (...args: unknown[]) => mockApi.getProduct(...args) }));

const summary = (id: string, status: number) => ({ id, orderNumber: `DRM-${id}`, status, subtotal: 1, deliveryCharge: 1, serviceCharge: 1, total: 901.75, currency: "INR", createdAtUtc: "2026-09-15T10:30:00Z" });
/** The amounts do not add up on purpose: a screen that calculates would show others. */
const order = (status: number, extra = {}) => ({
  ...summary("order-1", status), subtotal: 777.25, deliveryCharge: 41, serviceCharge: 12.5, updatedAtUtc: "2026-09-15T10:30:00Z",
  items: [{ productId: "product-1", productName: "Brass Diya", sku: "DIY-1", quantity: 3, unitPrice: 100, taxAmount: 0, discountAmount: 0, lineTotal: 311.5, currency: "INR" }],
  address: { contactName: "Asha Patil", contactPhone: "+911234567890", addressLine1: "Flat 101", addressLine2: null, city: "Thane", state: "MH", postalCode: "400601", country: "IN" },
  ...extra,
});
const page = (number: number, totalCount: number, ...items: ReturnType<typeof summary>[]) => ({ items, page: number, pageSize: 20, totalCount });
const refusal = (status: number, code: string) => ({ isAxiosError: true, message: "x", response: { status, data: { title: "Generic title", code } } });
const timeout = { isAxiosError: true, message: "timeout", code: "ECONNABORTED" };

let queryClient: QueryClient;
const wrapper = ({ children }: { children: React.ReactNode }) => <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;

beforeEach(() => {
  jest.resetAllMocks();
  queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  useAuthStore.setState({ status: "authenticated", user: { id: "customer-1", scope: "CUSTOMER", sessionId: "s" } });
  mockApi.getProduct.mockRejectedValue({ isAxiosError: true, message: "x", response: { status: 404, data: {} } });
  mockApi.getOrder.mockResolvedValue(order(1));
});
afterEach(() => queryClient.clear());

describe("My Orders", () => {
  it("offers a filter for exactly the statuses of the server", async () => {
    mockApi.getOrders.mockResolvedValue(page(1, 1, summary("a", 1)));
    const screen = await render(<OrdersScreen />, { wrapper });
    const filters = within(await screen.findByTestId("order-filters"));
    for (const label of ["All", "Pending", "Confirmed", "Processing", "Ready for Delivery", "Out for Delivery", "Delivered", "Cancelled"]) expect(filters.getByText(label)).toBeTruthy();
    expect(filters.getAllByRole("button")).toHaveLength(8);
  });

  it("finds an order with the chosen status on a later page, and leaves the others out", async () => {
    mockApi.getOrders.mockImplementation(async ({ page: number }: { page: number }) => (number === 1 ? page(1, 41, summary("a", 1), summary("b", 2)) : number === 2 ? page(2, 41, summary("b", 2)) : page(3, 41, summary("c", 7))));
    const screen = await render(<OrdersScreen />, { wrapper });
    await fireEvent.press(await screen.findByTestId("order-filter-7"));
    expect(await screen.findByTestId("order-card-c")).toBeTruthy();
    expect(screen.queryByTestId("order-card-a")).toBeNull();
    expect(mockApi.getOrders.mock.calls.map(([query]) => query.page)).toEqual([1, 2, 3]);

    // All again, and the order that was on two pages is there once.
    await fireEvent.press(screen.getByTestId("order-filter-all"));
    expect(screen.getAllByTestId("order-card-b")).toHaveLength(1);
  });

  it("says that there is none only after it has seen every page", async () => {
    let answer: (value: unknown) => void = () => undefined;
    mockApi.getOrders.mockResolvedValueOnce(page(1, 21, summary("a", 1))).mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    const screen = await render(<OrdersScreen />, { wrapper });
    await fireEvent.press(await screen.findByTestId("order-filter-6"));
    expect(await screen.findByTestId("orders-loading-more")).toBeTruthy();
    expect(screen.queryByTestId("orders-filter-empty")).toBeNull();
    await act(async () => answer(page(2, 21, summary("b", 2))));
    expect(await screen.findByText("No Delivered orders")).toBeTruthy();
    await fireEvent.press(screen.getByText("Show All Orders"));
    expect(screen.getByTestId("order-card-a")).toBeTruthy();
  });

  it("stops after a failed page and goes on when asked to", async () => {
    mockApi.getOrders.mockResolvedValueOnce(page(1, 21, summary("a", 1))).mockRejectedValueOnce(timeout);
    const screen = await render(<OrdersScreen />, { wrapper });
    await fireEvent.press(await screen.findByTestId("order-filter-7"));
    expect(await screen.findByTestId("orders-more-error")).toBeTruthy();
    expect(screen.queryByTestId("orders-filter-empty")).toBeNull();
    expect(mockApi.getOrders).toHaveBeenCalledTimes(2);
    mockApi.getOrders.mockResolvedValue(page(2, 21, summary("c", 7)));
    await fireEvent.press(screen.getByLabelText("Try Again"));
    expect(await screen.findByTestId("order-card-c")).toBeTruthy();
  });

  it("shows an order with a status that the app does not know", async () => {
    mockApi.getOrders.mockResolvedValue(page(1, 1, summary("a", 99)));
    const screen = await render(<OrdersScreen />, { wrapper });
    expect(await screen.findByText("Status unavailable")).toBeTruthy();
  });
});

describe("Order details", () => {
  it("shows the amounts, the address and the items as the server stored them", async () => {
    const screen = await render(<OrderDetailsScreen />, { wrapper });
    expect(await screen.findByText("Order #DRM-order-1")).toBeTruthy();
    for (const text of ["₹777.25", "₹41", "₹12.50", "₹901.75", "₹311.50", "Qty 3 × ₹100", "Asha Patil", "Waiting for the shop to confirm your order."]) expect(screen.getByText(text)).toBeTruthy();
    expect(screen.queryByText(/tracking|arriv|estimated|paid|payment/i)).toBeNull();
    expect(screen.getByTestId("image-placeholder")).toBeTruthy();
  });

  it("uses the photo of the catalogue if it still has the product", async () => {
    mockApi.getProduct.mockResolvedValue({ id: "product-1", imageUrl: "/api/v1/products/product-1/image?v=1" });
    const screen = await render(<OrderDetailsScreen />, { wrapper });
    expect(await screen.findByTestId("product-photo")).toBeTruthy();
  });

  it.each([[2, "Confirmed"], [3, "Processing"], [4, "Ready for Delivery"], [5, "Out for Delivery"], [6, "Delivered"], [7, "Cancelled"], [99, "Status unavailable"]])("with status %s it is %s and offers no cancellation", async (status, label) => {
    mockApi.getOrder.mockResolvedValue(order(status));
    const screen = await render(<OrderDetailsScreen />, { wrapper });
    expect(await screen.findByText(label)).toBeTruthy();
    expect(screen.queryByTestId("cancel-order")).toBeNull();
  });

  it.each([[1, 1], [2, 2], [3, 3], [4, 4], [5, 5], [6, 6], [7, null], [99, null]])("with status %s the order is at step %s", async (status, step) => {
    mockApi.getOrder.mockResolvedValue(order(status));
    const screen = await render(<OrderDetailsScreen />, { wrapper });
    await screen.findByTestId("order-status");
    if (step === null) {
      expect(screen.queryByTestId("order-progress")).toBeNull();
      return;
    }
    expect(screen.getByText(`Step ${step} of 6`)).toBeTruthy();
    expect(screen.getAllByTestId("step-done")).toHaveLength(step);
  });

  it("goes back to the list when it was opened directly", async () => {
    mockRouter.canGoBack.mockReturnValue(false);
    const screen = await render(<OrderDetailsScreen />, { wrapper });
    await fireEvent.press(screen.getByLabelText("Go back to orders"));
    expect(mockRouter.replace).toHaveBeenCalledWith("/(protected)/orders");
  });
});

describe("cancelling", () => {
  const open = async () => {
    const screen = await render(<OrderDetailsScreen />, { wrapper });
    await fireEvent.press(await screen.findByTestId("cancel-order"));
    return screen;
  };

  it("asks first, then cancels once and shows the new status", async () => {
    mockApi.cancelOrder.mockResolvedValue(undefined);
    const screen = await open();
    await fireEvent.press(screen.getByTestId("cancel-keep"));
    expect(mockApi.cancelOrder).not.toHaveBeenCalled();

    await fireEvent.press(screen.getByTestId("cancel-order"));
    mockApi.getOrder.mockResolvedValue(order(7));
    await fireEvent.press(screen.getByTestId("cancel-confirm"));
    expect(await screen.findByTestId("cancel-success")).toBeTruthy();
    expect(screen.getByText("Cancelled")).toBeTruthy();
    expect(screen.queryByTestId("cancel-order")).toBeNull();
    expect(mockApi.cancelOrder.mock.calls).toEqual([["order-1", "cancel-order-1"]]);
    expect(mockApi.getOrder).toHaveBeenCalledTimes(2);
  });

  it("believes the cancellation although the order cannot be loaded again", async () => {
    mockApi.cancelOrder.mockResolvedValue(undefined);
    const screen = await open();
    mockApi.getOrder.mockRejectedValue(timeout);
    await fireEvent.press(screen.getByTestId("cancel-confirm"));
    expect(await screen.findByTestId("cancel-success")).toBeTruthy();
    expect(screen.queryByTestId("cancel-order")).toBeNull();
  });

  it("explains that the shop was faster, and shows its status", async () => {
    mockApi.cancelOrder.mockRejectedValue(refusal(409, "order_state_conflict"));
    const screen = await open();
    mockApi.getOrder.mockResolvedValue(order(2));
    await fireEvent.press(screen.getByTestId("cancel-confirm"));
    expect(await screen.findByText("Confirmed")).toBeTruthy();
    expect(await screen.findByText(/can no longer be cancelled/)).toBeTruthy();
    expect(screen.queryByTestId("cancel-order")).toBeNull();
  });

  it("repeats with the same key after an unclear answer", async () => {
    mockApi.cancelOrder.mockRejectedValueOnce(timeout).mockResolvedValue(undefined);
    const screen = await open();
    await fireEvent.press(screen.getByTestId("cancel-confirm"));
    expect(await screen.findByText(/couldn't confirm the cancellation/)).toBeTruthy();
    await fireEvent.press(await screen.findByTestId("cancel-order"));
    mockApi.getOrder.mockResolvedValue(order(7));
    await fireEvent.press(screen.getByTestId("cancel-confirm"));
    expect(await screen.findByTestId("cancel-success")).toBeTruthy();
    expect(mockApi.cancelOrder.mock.calls).toEqual([["order-1", "cancel-order-1"], ["order-1", "cancel-order-1"]]);
  });

  it("is sent once for two taps in the same moment", async () => {
    mockApi.cancelOrder.mockReturnValue(new Promise(() => undefined));
    const { result } = await renderHook(() => useCancelOrder("order-1"), { wrapper });
    await act(async () => {
      result.current.cancel();
      result.current.cancel();
    });
    await waitFor(() => expect(result.current.pending).toBe(true));
    expect(mockApi.cancelOrder).toHaveBeenCalledTimes(1);
  });
});
