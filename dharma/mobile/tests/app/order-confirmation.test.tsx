import React from "react";
import { fireEvent, render, waitFor } from "@testing-library/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";

import OrderConfirmationScreen from "../../app/(protected)/orders/confirmation/[orderId]";
import { useAuthStore } from "../../src/auth/store";
import { createdOrderKey } from "../../src/features/orders/createdOrder";

const mockRouter = { navigate: jest.fn(), replace: jest.fn() };
let mockParams: { orderId?: string | string[] } = {};
jest.mock("expo-router", () => {
  const { Text } = jest.requireActual("react-native");
  return {
    router: { navigate: (...args: unknown[]) => mockRouter.navigate(...args), replace: (...args: unknown[]) => mockRouter.replace(...args) },
    useLocalSearchParams: () => mockParams,
    Redirect: ({ href }: { href: string }) => <Text>{`redirect ${href}`}</Text>,
  };
});
jest.mock("react-native-safe-area-context", () => ({ SafeAreaView: ({ children }: { children: React.ReactNode }) => children }));
const mockApi = { getOrder: jest.fn(), createOrder: jest.fn(), cancelOrder: jest.fn() };
jest.mock("../../src/api/orders", () => ({
  getOrder: (...args: unknown[]) => mockApi.getOrder(...args),
  createOrder: (...args: unknown[]) => mockApi.createOrder(...args),
  cancelOrder: (...args: unknown[]) => mockApi.cancelOrder(...args),
}));

const order = {
  id: "order-1", orderNumber: "DRM-ABC123", status: 1, createdAtUtc: "2026-09-15T10:30:00Z", updatedAtUtc: "2026-09-15T10:30:00Z",
  subtotal: 700, deliveryCharge: 41, serviceCharge: 12.5, total: 1801.75, currency: "INR", items: [],
  address: { contactName: "Asha Patil", contactPhone: "+911234567890", addressLine1: "Flat 101", addressLine2: null, city: "Thane", state: "MH", postalCode: "400601", country: "IN" },
};
const created = { id: "order-1", orderNumber: "DRM-ABC123", status: 1, subtotal: 700, deliveryFee: 41, serviceCharge: 12.5, total: 1801.75, currency: "INR", createdAtUtc: order.createdAtUtc };
const networkError = { isAxiosError: true, message: "Network Error", code: "ERR_NETWORK" };

let queryClient: QueryClient;
const show = () => render(<QueryClientProvider client={queryClient}><OrderConfirmationScreen /></QueryClientProvider>);

beforeEach(() => {
  jest.resetAllMocks();
  mockParams = { orderId: "order-1" };
  queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  useAuthStore.setState({ status: "authenticated", user: { id: "customer-1", scope: "CUSTOMER", sessionId: "s" } });
  mockApi.getOrder.mockResolvedValue(order);
});
afterEach(() => queryClient.clear());

describe("Order confirmation", () => {
  it("shows number, date, total, status and address of the real order, and claims neither a payment nor a delivery date", async () => {
    const screen = await show();
    expect(await screen.findByText("Order placed successfully")).toBeTruthy();
    for (const text of ["DRM-ABC123", "15 Sep 2026", "₹1,801.75", "Pending", "Asha Patil", "Thane, MH 400601"]) expect(screen.getByText(text)).toBeTruthy();
    expect(screen.queryByText(/paid|payment|arriv|deliver(ed|y) (by|on)|estimated/i)).toBeNull();
    expect(mockApi.getOrder.mock.calls).toEqual([["order-1"]]);
  });

  it("opens the order and leads back to the shop, without ordering anything", async () => {
    const screen = await show();
    await screen.findByText("Order placed successfully");
    await fireEvent.press(screen.getByText("View Order"));
    expect(mockRouter.navigate).toHaveBeenCalledWith("/(protected)/orders/order-1");
    await fireEvent.press(screen.getByText("Continue Shopping"));
    expect(mockRouter.replace).toHaveBeenCalledWith("/(protected)/samagri");
    expect(mockApi.createOrder).not.toHaveBeenCalled();
    expect(mockApi.cancelOrder).not.toHaveBeenCalled();
  });

  it("shows the state of now after a repeated checkout, not the one in its first answer", async () => {
    queryClient.setQueryData(createdOrderKey("order-1"), created);
    mockApi.getOrder.mockResolvedValue({ ...order, status: 2 });
    const screen = await show();
    expect(await screen.findByText("Confirmed")).toBeTruthy();
    expect(screen.queryByText("Pending")).toBeNull();
  });

  it("does not call a cancelled order a success", async () => {
    queryClient.setQueryData(createdOrderKey("order-1"), created);
    mockApi.getOrder.mockResolvedValue({ ...order, status: 7 });
    const screen = await show();
    expect(await screen.findByText("This order was cancelled")).toBeTruthy();
    expect(screen.queryByText("Order placed successfully")).toBeNull();
  });

  it("claims nothing while the order loads", async () => {
    queryClient.setQueryData(createdOrderKey("order-1"), created);
    mockApi.getOrder.mockReturnValue(new Promise(() => undefined));
    const screen = await show();
    expect(screen.getByTestId("confirmation-loading")).toBeTruthy();
    expect(screen.queryByText("Order placed successfully")).toBeNull();
  });

  it("still shows what the checkout answered if the order cannot be loaded, without a status, and can try again", async () => {
    queryClient.setQueryData(createdOrderKey("order-1"), created);
    mockApi.getOrder.mockRejectedValueOnce(networkError);
    const screen = await show();
    expect(await screen.findByTestId("confirmation-partial")).toBeTruthy();
    expect(screen.getByText("DRM-ABC123")).toBeTruthy();
    expect(screen.getByText("₹1,801.75")).toBeTruthy();
    expect(screen.queryByText("Pending")).toBeNull();

    await fireEvent.press(screen.getByText("Try Again"));
    expect(await screen.findByText("Asha Patil")).toBeTruthy();
    expect(screen.getByText("Pending")).toBeTruthy();
  });

  it("after a restart, with nothing but the id, reports a failure as a failure", async () => {
    mockApi.getOrder.mockRejectedValueOnce(networkError);
    const screen = await show();
    expect(await screen.findByTestId("confirmation-error")).toBeTruthy();
    expect(screen.queryByText("Order placed successfully")).toBeNull();
    await fireEvent.press(screen.getByText("Try Again"));
    expect(await screen.findByText("Order placed successfully")).toBeTruthy();
  });

  it("says that an order which is not this customer's was not found", async () => {
    mockApi.getOrder.mockRejectedValue({ isAxiosError: true, message: "x", response: { status: 404, data: {} } });
    const screen = await show();
    expect(await screen.findByText("Order not found")).toBeTruthy();
    expect(screen.queryByText("Try Again")).toBeNull();
  });

  it("needs a signed-in customer", async () => {
    useAuthStore.setState({ status: "unauthenticated", user: null });
    const screen = await show();
    await waitFor(() => expect(screen.getByText("redirect /(public)/login")).toBeTruthy());
    expect(mockApi.getOrder).not.toHaveBeenCalled();
  });
});
