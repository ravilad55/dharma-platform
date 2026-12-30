import React from "react";
import { act, fireEvent, waitFor } from "@testing-library/react-native";

import FoodConfirmationScreen from "../../app/(protected)/food/orders/[orderId]/confirmation";
import FoodOrderScreen from "../../app/(protected)/food/orders/[orderId]/index";
import FoodPaymentScreen from "../../app/(protected)/food/orders/[orderId]/payment";
import FoodOrdersScreen from "../../app/(protected)/food/orders/index";
import AddressCreateScreen from "../../app/(protected)/address-create";
import { momentText, paymentText, progressText, statusText, timeText } from "../../src/features/food/order/orderText";
import { addressForFood, useFoodAddressStore } from "../../src/features/food/order/foodAddress";
import { useOrderReviewStore } from "../../src/features/orders/orderReviewStore";
import { endSession, everyWord, FakeServer, foodOrder, fullAddress, onlineOrder, ORDER, orderSummary, show, startSession } from "./foodKit";
import { mockDevice, mockParams, mockRouter } from "./mocks";

jest.mock("expo-router", () => jest.requireActual("./mocks").routerModule);
jest.mock("expo-secure-store", () => jest.requireActual("./mocks").secureStoreModule);
jest.mock("expo-crypto", () => jest.requireActual("./mocks").cryptoModule);
jest.mock("react-native-safe-area-context", () => jest.requireActual("./mocks").safeAreaModule);

const LIST = "/food/orders";
const PATH = `${LIST}/${ORDER}`;
/** Words that would tell what a restaurant does. They belong only to an order whose state says so. */
const invented = /preparing your|is being prepared|on the way|on its way|accepted your|ready to collect|delivered|minutes away|estimated/i;
let server: FakeServer;

beforeEach(() => {
  jest.clearAllMocks();
  mockDevice.clear();
  mockParams.current = { orderId: ORDER };
  server = new FakeServer();
  startSession();
});
afterEach(() => {
  jest.useRealTimers();
  endSession();
});

describe("Food orders", () => {
  const page = (items: ReturnType<typeof orderSummary>[], number = 1, totalCount = items.length) => ({ data: { items, page: number, pageSize: 20, totalCount } });

  it("shows loading, then each order with state, payment and total, and opens one", async () => {
    server.routes[LIST] = () => page([orderSummary({ id: "o2", outletName: "Cloud Kitchen", status: "pending_payment", paymentMethod: "online", paymentStatus: "failed" }), orderSummary()]);
    const send = server.hold(LIST);
    const screen = await show(<FoodOrdersScreen />);
    expect(screen.getByTestId("food-orders-loading")).toBeTruthy();
    await send();
    expect(await screen.findByLabelText(/Cloud Kitchen, order FOOD-ABCDEFGH12, Waiting for payment, Delivery · 2 items .* total ₹215.75, The last payment failed/)).toBeTruthy();
    expect(screen.getByText("To be paid in cash on delivery")).toBeTruthy();
    expect(screen.getAllByTestId(/^tab-/)).toHaveLength(5);
    await fireEvent.press(screen.getByTestId(`food-order-${ORDER}`));
    expect(mockRouter.push).toHaveBeenCalledWith({ pathname: "/(protected)/food/orders/[orderId]", params: { orderId: ORDER } });
    expect(server.to(LIST).map(({ query }) => query)).toEqual(["page=1&pageSize=20"]);
    // The orders of Pooja Samagri are another list.
    expect(server.to("/orders")).toHaveLength(0);
    await fireEvent.press(screen.getByTestId("switch-samagri"));
    expect(mockRouter.dismissTo).toHaveBeenCalledWith("/(protected)/orders");
  });

  it("loads the next page, and shows an order that is on both only once", async () => {
    const first = Array.from({ length: 20 }, (_, index) => orderSummary({ id: `o${index}` }));
    server.routes[LIST] = ({ query }) => (query.includes("page=1") ? page(first, 1, 21) : page([first[19], orderSummary({ id: "last" })], 2, 21));
    const screen = await show(<FoodOrdersScreen />);
    await fireEvent(await screen.findByTestId("food-orders"), "endReached");
    await waitFor(() => expect(server.to(LIST)).toHaveLength(2));
    await waitFor(() => expect(screen.getByTestId("food-orders").props.data).toHaveLength(21));
  });

  it("shows an empty list and an error", async () => {
    server.routes[LIST] = () => page([]);
    let screen = await show(<FoodOrdersScreen />);
    await fireEvent.press(await screen.findByText("Find Food"));
    expect(mockRouter.dismissTo).toHaveBeenCalledWith("/(protected)/food");
    await screen.unmount();
    server.routes[LIST] = () => ({ status: 429, data: { title: "internal" } });
    screen = await show(<FoodOrdersScreen />);
    expect(await screen.findByText("Too many requests. Please try again shortly.")).toBeTruthy();
    server.routes[LIST] = () => page([orderSummary()]);
    await fireEvent.press(screen.getByText("Try Again"));
    expect(await screen.findByTestId(`food-order-${ORDER}`)).toBeTruthy();
  });
});

describe("Food order", () => {
  it("shows the order as the server keeps it, and says honestly that the restaurant has not accepted it yet", async () => {
    server.routes[PATH] = () => ({ data: foodOrder() });
    const screen = await show(<FoodOrderScreen />);
    expect(await screen.findByText("Order received")).toBeTruthy();
    expect(screen.getByText("Full · Naan")).toBeTruthy();
    expect(screen.getByText("Qty 2 × ₹90")).toBeTruthy();
    expect(screen.getByLabelText("Order total, ₹215.75")).toBeTruthy();
    expect(screen.getByLabelText("Method, Cash on delivery")).toBeTruthy();
    expect(screen.getByText(/2 Test Lane/)).toBeTruthy();
    expect(screen.getByTestId("food-order-progress")).toHaveTextContent("Example Restaurant has not accepted the order yet. This page changes by itself.");
    expect(screen.queryByTestId("food-order-pay")).toBeNull();
    expect(everyWord(screen)).not.toMatch(invented);
  });

  it("leads an unpaid order to its payment", async () => {
    server.routes[PATH] = () => ({ data: onlineOrder() });
    const screen = await show(<FoodOrderScreen />);
    await fireEvent.press(await screen.findByTestId("food-order-pay"));
    expect(mockRouter.push).toHaveBeenCalledWith({ pathname: "/(protected)/food/orders/[orderId]/payment", params: { orderId: ORDER } });
    expect(screen.getByText(new RegExp(`Please pay by ${timeText("2026-12-29T09:15:00Z")}`))).toBeTruthy();
    expect(screen.queryByText("Order received")).toBeNull();
  });

  it("shows a cloud kitchen without a street, and where a takeaway is collected", async () => {
    server.routes[PATH] = () => ({ data: foodOrder({ fulfilment: "takeaway", address: null, contact: { name: null, phone: "+919100000099" }, outlet: { id: "o", name: "Cloud Kitchen", kind: "cloud_kitchen" }, collection: { address: null, instructions: "Blue gate" } }) });
    const screen = await show(<FoodOrderScreen />);
    expect(await screen.findByText("Blue gate")).toBeTruthy();
    expect(screen.getByText("The app does not show the street of a cloud kitchen.")).toBeTruthy();
    expect(screen.getByLabelText("Status, To be paid in cash when you collect")).toBeTruthy();
    expect(screen.queryByTestId("amount-fee")).toBeNull();
  });

  it("keeps an order on the screen that cannot be loaded again, and does not show one of somebody else", async () => {
    jest.useFakeTimers();
    server.routes[PATH] = () => ({ data: foodOrder() });
    let screen = await show(<FoodOrderScreen />);
    await screen.findByTestId("food-order");
    server.routes[PATH] = () => "offline";
    await act(async () => jest.advanceTimersByTime(65_000));
    await act(async () => jest.advanceTimersByTime(2_000));
    expect(await screen.findByTestId("food-stale")).toBeTruthy();
    expect(screen.getByText("Order received")).toBeTruthy();
    await screen.unmount();
    jest.useRealTimers();
    server.routes[PATH] = () => ({ status: 404, data: {} });
    screen = await show(<FoodOrderScreen />);
    expect(await screen.findByTestId("food-order-missing")).toBeTruthy();
  });

  it("claims nothing for states that it does not know", () => {
    expect(statusText(foodOrder({ status: "teleported" }))).toEqual({ label: "Please check later", tone: "neutral" });
    expect(paymentText(foodOrder({ paymentMethod: "online", paymentStatus: "teleported" }))).toBe("Please check later");
    const online = (paymentStatus: string) => paymentText(onlineOrder({ paymentStatus }));
    expect(["pending", "initiated", "succeeded", "failed", "cancelled", "refund_pending", "refunded"].map(online)).toEqual(["Not paid yet", "Not confirmed yet", "Paid", "The last payment failed", "Not paid", "Refund in progress", "Refunded"]);
    expect(timeText(null)).toBe("");
  });
});

describe("The progress of a food order", () => {
  const at = (minute: number) => `2026-12-29T09:${String(minute).padStart(2, "0")}:00Z`;
  const history = (...states: string[]) => states.map((status, index) => ({ status, at: at(5 + index * 7) }));

  it.each([
    ["accepted", "delivery", "Accepted", "Example Restaurant has accepted the order."],
    ["preparing", "delivery", "Being prepared", "Example Restaurant is preparing your order."],
    ["ready_for_pickup", "takeaway", "Ready for pickup", "You can collect your order."],
    ["ready_for_dispatch", "delivery", "Ready for delivery", "Your order is ready and waits to be sent out."],
    ["dispatched", "delivery", "On its way", "Your order has left the kitchen."],
    ["completed", "delivery", "Delivered", null],
    ["completed", "takeaway", "Collected", null],
  ] as const)("shows %s (%s) only when the server says so", (status, fulfilment, label, text) => {
    const order = foodOrder({ status, fulfilment });
    expect(statusText(order).label).toBe(label);
    expect(progressText(order)).toBe(text);
  });

  it("shows what has happened with the times of the server, and nothing that may come", async () => {
    server.routes[PATH] = () => ({ data: foodOrder({ status: "preparing", history: history("placed", "accepted", "preparing") }) });
    const screen = await show(<FoodOrderScreen />);
    expect(await screen.findByTestId("food-order-status")).toBeTruthy();
    expect(screen.getAllByTestId(/^order-moment-/).map((moment) => moment.props.accessibilityLabel)).toEqual([`Order received, ${momentText(at(5))}`, `Accepted, ${momentText(at(12))}`, `Being prepared, ${momentText(at(19))}`]);
    expect(everyWord(screen)).not.toMatch(/on its way|delivered|minutes|estimated|arrive/i);
  });

  it("asks again every 20 seconds while the order is under way, and shows the next state", async () => {
    jest.useFakeTimers();
    server.routes[PATH] = () => ({ data: foodOrder({ history: history("placed") }) });
    const screen = await show(<FoodOrderScreen />);
    expect(await screen.findByText(/has not accepted the order yet/)).toBeTruthy();
    server.routes[PATH] = () => ({ data: foodOrder({ status: "completed", history: history("placed", "accepted", "completed") }) });
    await act(async () => jest.advanceTimersByTime(21_000));
    expect(await screen.findByTestId("order-moment-completed")).toBeTruthy();
    // Afterwards it is as calm as every other screen.
    const asked = server.to(PATH).length;
    await act(async () => jest.advanceTimersByTime(41_000));
    expect(server.to(PATH)).toHaveLength(asked);
  });

  it("explains every end in fixed words, without a refund that nobody has promised", () => {
    const text = (status: string, endReason: string | null, changes = {}) => progressText(foodOrder({ status, endReason, ...changes }));
    const all = [
      ...["too_busy", "item_unavailable", "closing_soon", "cannot_deliver", "other", null, "new_reason"].map((reason) => text("rejected", reason)),
      ...["customer_request", "customer_unreachable", "not_collected", "cannot_fulfil", "other", null].map((reason) => text("cancelled", reason)),
      text("expired", "not_accepted_in_time"), text("expired", "not_paid_in_time"),
    ];
    expect(all[4]).toBe("Example Restaurant did not accept the order.");
    expect(all[6]).toBe(all[4]);
    expect(all[13]).toMatch(/did not accept the order in time/);
    expect(all[14]).toMatch(/not paid in time/);
    for (const one of all) expect(one).toMatch(/\w/);
    expect(all.join(" ")).not.toMatch(/refund|money back|other|new_reason|_/i);
    expect(statusText(foodOrder({ status: "expired", endReason: "not_accepted_in_time" })).label).toBe("Not accepted in time");
    expect(statusText(onlineOrder({ status: "expired" })).label).toBe("Not paid in time");
  });

  it("never says that cash was paid or is missing", async () => {
    const cash = (changes: object) => paymentText(foodOrder(changes));
    expect([cash({}), cash({ status: "completed" }), cash({ status: "completed", fulfilment: "takeaway" }), cash({ status: "rejected" }), cash({ status: "expired", endReason: "not_accepted_in_time" }), cash({ status: "cancelled" })])
      .toEqual(["To be paid in cash on delivery", "Cash on delivery", "Cash at pickup", "Nothing to pay", "Nothing to pay", "Nothing to pay"]);
    server.routes[PATH] = () => ({ data: foodOrder({ status: "completed" }) });
    const screen = await show(<FoodOrderScreen />);
    expect(await screen.findByLabelText("Method, Cash on delivery")).toBeTruthy();
    expect(screen.queryByTestId("food-payment-status")).toBeNull();
    expect(everyWord(screen)).not.toMatch(/not paid|unpaid/i);
  });

  it("says that Dharma checks the payment of a paid order that was not accepted", async () => {
    server.routes[PATH] = () => ({ data: onlineOrder({ status: "rejected", endReason: "too_busy", paymentStatus: "succeeded", paymentInReview: true, history: history("pending_payment", "placed", "rejected") }) });
    const screen = await show(<FoodOrderScreen />);
    expect(await screen.findByText("Example Restaurant has too many orders at the moment and did not accept yours.")).toBeTruthy();
    expect(screen.getByLabelText("Status, Payment received. The order has ended, so Dharma is checking the payment.")).toBeTruthy();
    expect(screen.getByTestId("food-payment-review")).toBeTruthy();
    expect(screen.getByTestId("order-moment-pending_payment").props.accessibilityLabel).toMatch(/^Ordered, /);
    expect(everyWord(screen)).not.toMatch(/refund/i);
  });

  it.each([["accepted", null], ["completed", null], ["rejected", "too_busy"], ["expired", "not_accepted_in_time"]])("leads from the payment to the order when it is %s", async (status, endReason) => {
    server.routes[PATH] = () => ({ data: onlineOrder({ status, endReason, paymentStatus: "succeeded" }) });
    await show(<FoodPaymentScreen />);
    await waitFor(() => expect(mockRouter.replace).toHaveBeenCalledWith({ pathname: "/(protected)/food/orders/[orderId]", params: { orderId: ORDER } }));
  });
});

describe("Confirmation", () => {
  it("shows number, total, payment and place, and leads to the order and back to food", async () => {
    server.routes[PATH] = () => ({ data: foodOrder() });
    const screen = await show(<FoodConfirmationScreen />);
    expect(await screen.findByText("Dharma has received your order for Example Restaurant.")).toBeTruthy();
    expect(screen.getByLabelText("Order number, FOOD-ABCDEFGH12")).toBeTruthy();
    expect(screen.getByLabelText("Total, ₹215.75")).toBeTruthy();
    expect(screen.getByLabelText("Payment, To be paid in cash on delivery")).toBeTruthy();
    expect(everyWord(screen)).not.toMatch(invented);
    await fireEvent.press(screen.getByTestId("confirmation-view"));
    expect(mockRouter.navigate).toHaveBeenCalledWith({ pathname: "/(protected)/food/orders/[orderId]", params: { orderId: ORDER } });
    await fireEvent.press(screen.getByTestId("confirmation-food"));
    expect(mockRouter.dismissTo).toHaveBeenCalledWith("/(protected)/food");
    expect(server.requests.every(({ method }) => method === "GET")).toBe(true);
  });

  it("still confirms an order that has already been accepted", async () => {
    server.routes[PATH] = () => ({ data: foodOrder({ status: "accepted" }) });
    const screen = await show(<FoodConfirmationScreen />);
    expect(await screen.findByText("Order received")).toBeTruthy();
  });

  it("does not confirm an order that is not paid, expired or cancelled", async () => {
    server.routes[PATH] = () => ({ data: onlineOrder() });
    let screen = await show(<FoodConfirmationScreen />);
    await waitFor(() => expect(mockRouter.replace).toHaveBeenCalledWith({ pathname: "/(protected)/food/orders/[orderId]/payment", params: { orderId: ORDER } }));
    await screen.unmount();
    for (const status of ["expired", "cancelled", "rejected", "teleported"]) {
      server.routes[PATH] = () => ({ data: onlineOrder({ status, paymentStatus: "cancelled" }) });
      screen = await show(<FoodConfirmationScreen />);
      expect(await screen.findByText("This order is not active")).toBeTruthy();
      expect(screen.queryByText("Order received")).toBeNull();
      await screen.unmount();
    }
  });
});

describe("An address for food", () => {
  const all = [fullAddress(), fullAddress({ id: "a2", postalCode: "560 001", isDefault: false })];
  it("is the chosen one, one with the typed PIN code, or that of Home", () => {
    expect(addressForFood(all, "a2", "411038", "a1")?.id).toBe("a2");
    expect(addressForFood(all, "gone", "560001", null)?.id).toBe("a2");
    expect(addressForFood(all, null, "110001", null)?.id).toBe("a1");
    expect(addressForFood(all, null, null, "a2")?.id).toBe("a2");
    expect(addressForFood([], "a2", "560001", "a2")).toBeNull();
  });

  it("is created from the food checkout without changing the one of Home", async () => {
    mockParams.current = { from: "food" };
    server.routes["POST /addresses"] = () => ({ status: 201, data: fullAddress({ id: "new" }) });
    const screen = await show(<AddressCreateScreen />);
    await screen.findByTestId("address-create-form");
    const values = { label: "Home", "contact-name": "Test Customer", "contact-phone": "+919100000099", "line-1": "2 Test Lane", city: "Pune", state: "Maharashtra", "postal-code": "411038" };
    for (const [field, value] of Object.entries(values)) await fireEvent.changeText(screen.getByTestId(`address-${field}`), value);
    await fireEvent.press(screen.getByTestId("save-address"));
    await waitFor(() => expect(mockRouter.dismissTo).toHaveBeenCalledWith("/(protected)/food/checkout"));
    expect(useFoodAddressStore.getState().addressId).toBe("new");
    expect(useOrderReviewStore.getState().selectedAddressId).toBeNull();
  });
});
