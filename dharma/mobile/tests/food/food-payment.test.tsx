import React from "react";
import { act, fireEvent, waitFor } from "@testing-library/react-native";

import FoodPaymentScreen from "../../app/(protected)/food/orders/[orderId]/payment";
import type { FoodPaymentStart } from "../../src/api/foodOrders";
import { paymentHandoffs } from "../../src/features/food/order/paymentHandoff";
import { PAYMENT_CHECK_MS } from "../../src/features/food/order/useFoodOrders";
import { endSession, everyWord, FakeServer, foodOrder, onlineOrder, ORDER, show, startSession } from "./foodKit";
import { mockDevice, mockParams, mockRouter } from "./mocks";

jest.mock("expo-router", () => jest.requireActual("./mocks").routerModule);
jest.mock("expo-secure-store", () => jest.requireActual("./mocks").secureStoreModule);
jest.mock("expo-crypto", () => jest.requireActual("./mocks").cryptoModule);
jest.mock("react-native-safe-area-context", () => jest.requireActual("./mocks").safeAreaModule);

const PATH = `/food/orders/${ORDER}`;
const start: FoodPaymentStart = { orderId: ORDER, attemptId: "attempt-1", provider: "testpay", gatewayOrderId: "g1", amountMinor: 21575, currency: "INR", expiresAt: "2026-12-29T09:15:00Z", clientFields: { publicKey: "p" } };
const confirmation = { pathname: "/(protected)/food/orders/[orderId]/confirmation", params: { orderId: ORDER } };
let server: FakeServer;
const checks = () => server.to(`${PATH}/payment/check`).length;
const now = (changes: Parameters<typeof onlineOrder>[0]) => {
  server.routes[PATH] = () => ({ data: onlineOrder(changes) });
  server.routes[`${PATH}/payment/check`] = () => ({ data: onlineOrder(changes) });
};

beforeEach(() => {
  jest.clearAllMocks();
  mockDevice.clear();
  mockParams.current = { orderId: ORDER };
  server = new FakeServer();
  now({});
  server.routes[`${PATH}/payment`] = () => ({ data: start });
  startSession();
});
afterEach(() => {
  jest.useRealTimers();
  delete paymentHandoffs.testpay;
  endSession();
});

describe("Online payment", () => {
  it("opens the component with the start of the server, then believes only the server", async () => {
    const handoff = jest.fn(async () => { now({ status: "placed", paymentStatus: "succeeded" }); });
    paymentHandoffs.testpay = handoff;
    const screen = await show(<FoodPaymentScreen />);
    await fireEvent.press(await screen.findByTestId("food-payment-pay"));
    await waitFor(() => expect(mockRouter.replace).toHaveBeenCalledWith(confirmation));
    expect(handoff.mock.calls).toEqual([[start]]);
    // No amount and no result of the app is sent.
    expect(server.requests.filter(({ method }) => method === "POST").map(({ path, body }) => [path, body])).toEqual([[`${PATH}/payment`, undefined], [`${PATH}/payment/check`, undefined]]);
  });

  it("does not say paid when the component says so and the server does not", async () => {
    paymentHandoffs.testpay = async () => { now({ paymentStatus: "initiated" }); return "success" as unknown as void; };
    const screen = await show(<FoodPaymentScreen />);
    await fireEvent.press(await screen.findByTestId("food-payment-pay"));
    expect(await screen.findByText("Waiting for the payment")).toBeTruthy();
    expect(screen.getByText(/do not pay again/)).toBeTruthy();
    expect(mockRouter.replace).not.toHaveBeenCalled();
    expect(everyWord(screen)).not.toMatch(/success|received|payment is complete/i);
  });

  it("asks the server also if the component fails, and offers another try after a failed payment", async () => {
    paymentHandoffs.testpay = async () => { now({ paymentStatus: "failed" }); throw new Error("internal closed"); };
    const screen = await show(<FoodPaymentScreen />);
    await fireEvent.press(await screen.findByTestId("food-payment-pay"));
    expect(await screen.findByText("The payment failed")).toBeTruthy();
    expect(screen.getByText("Try Again, ₹215.75")).toBeTruthy();
    expect(everyWord(screen)).not.toMatch(/internal/);
    paymentHandoffs.testpay = async () => now({ status: "placed", paymentStatus: "succeeded" });
    await fireEvent.press(screen.getByTestId("food-payment-pay"));
    await waitFor(() => expect(mockRouter.replace).toHaveBeenCalledWith(confirmation));
  });

  it("opens one payment for two quick taps", async () => {
    paymentHandoffs.testpay = jest.fn(async () => undefined);
    const send = server.hold(`${PATH}/payment`);
    const screen = await show(<FoodPaymentScreen />);
    const button = await screen.findByTestId("food-payment-pay");
    await act(async () => {
      button.props.onClick({ stopPropagation: () => {}, nativeEvent: {} });
      button.props.onClick({ stopPropagation: () => {}, nativeEvent: {} });
    });
    await send();
    await waitFor(() => expect(checks()).toBe(1));
    expect(server.to(`${PATH}/payment`)).toHaveLength(1);
    expect(paymentHandoffs.testpay).toHaveBeenCalledTimes(1);
  });

  it("keeps asking while the payment is open, and moves on by itself", async () => {
    jest.useFakeTimers();
    now({ paymentStatus: "initiated" });
    const screen = await show(<FoodPaymentScreen />);
    await screen.findByTestId("food-payment-check");
    expect(checks()).toBe(0);
    await act(async () => jest.advanceTimersByTime(PAYMENT_CHECK_MS + 10));
    expect(checks()).toBe(1);
    now({ status: "placed", paymentStatus: "succeeded" });
    await act(async () => jest.advanceTimersByTime(PAYMENT_CHECK_MS + 10));
    await waitFor(() => expect(mockRouter.replace).toHaveBeenCalledWith(confirmation));
    const asked = checks();
    await act(async () => jest.advanceTimersByTime(PAYMENT_CHECK_MS * 3));
    expect(checks()).toBe(asked);
  });

  it("does not ask while nothing was started", async () => {
    jest.useFakeTimers();
    const screen = await show(<FoodPaymentScreen />);
    await screen.findByTestId("food-payment-pay");
    await act(async () => jest.advanceTimersByTime(PAYMENT_CHECK_MS * 3));
    expect(checks()).toBe(0);
  });

  it("does not let a slow answer replace a newer one", async () => {
    jest.useFakeTimers();
    now({ paymentStatus: "initiated" });
    const screen = await show(<FoodPaymentScreen />);
    await screen.findByTestId("food-payment-check");
    const sendOld = server.hold(`${PATH}/payment/check`);
    await act(async () => jest.advanceTimersByTime(PAYMENT_CHECK_MS + 10));
    expect(checks()).toBe(1);
    now({ paymentStatus: "failed" });
    await fireEvent.press(screen.getByTestId("food-payment-check"));
    expect(await screen.findByText("The payment failed")).toBeTruthy();
    await sendOld();
    // A new answer reaches the page only when the clock runs on.
    await act(async () => jest.advanceTimersByTime(100));
    expect(screen.getByText("The payment failed")).toBeTruthy();
  });

  it.each([
    [{ status: 409, data: { code: "payment_window_over", title: "internal" } }, "The time to pay is over."],
    [{ status: 409, data: { code: "payment_attempts_exhausted" } }, /too many payments have failed/],
    [{ status: 503, data: { code: "payment_outcome_unknown" } }, "The payment service did not answer. Please try again."],
    ["offline" as const, /could not be started or checked. Please check your connection/],
  ])("says why no payment can start, and reads the order again: %j", async (answer, text) => {
    paymentHandoffs.testpay = jest.fn();
    server.routes[`${PATH}/payment`] = () => answer;
    const screen = await show(<FoodPaymentScreen />);
    await fireEvent.press(await screen.findByTestId("food-payment-pay"));
    expect(await screen.findByText(text)).toBeTruthy();
    expect(paymentHandoffs.testpay).not.toHaveBeenCalled();
    expect(server.to(PATH)).toHaveLength(2);
    expect(everyWord(screen)).not.toMatch(/internal/);
  });

  it("says that the app is too old for the provider of the server", async () => {
    const screen = await show(<FoodPaymentScreen />);
    await fireEvent.press(await screen.findByTestId("food-payment-pay"));
    expect(await screen.findByText(/cannot open the payment page/)).toBeTruthy();
  });

  it.each([
    [{ status: "expired", paymentStatus: "cancelled" }, "The time to pay is over", "Not paid"],
    [{ status: "expired", paymentStatus: "succeeded", paymentInReview: true }, "The time to pay is over", /Dharma is checking it/],
    [{ status: "cancelled", paymentStatus: "succeeded", paymentInReview: true }, "This order was cancelled", /Dharma is checking it/],
  ])("shows an order that is over, and offers no payment: %j", async (state, title, payment) => {
    now(state);
    const screen = await show(<FoodPaymentScreen />);
    expect(await screen.findByText(title)).toBeTruthy();
    expect(screen.getByText(payment)).toBeTruthy();
    expect(screen.queryByTestId("food-payment-pay")).toBeNull();
    // No promise about a refund that nobody has made.
    expect(everyWord(screen)).not.toMatch(/refund/i);
  });

  it("does not show an order of somebody else", async () => {
    server.routes[PATH] = () => ({ status: 404, data: { code: "food_order_not_found" } });
    const screen = await show(<FoodPaymentScreen />);
    expect(await screen.findByTestId("food-order-missing")).toBeTruthy();
    expect(foodOrder().id).toBe(ORDER);
  });
});
