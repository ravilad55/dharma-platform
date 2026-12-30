import React from "react";
import { act, fireEvent, waitFor } from "@testing-library/react-native";

import FoodCheckoutScreen from "../../app/(protected)/food/checkout";
import type { FoodQuote } from "../../src/api/foodOrders";
import { useFoodPlacing } from "../../src/features/food/order/placeOrder";
import { paymentHandoffs } from "../../src/features/food/order/paymentHandoff";
import { useFoodAddressStore } from "../../src/features/food/order/foodAddress";
import { useFoodPinStore } from "../../src/features/food/pinStore";
import { useOrderReviewStore } from "../../src/features/orders/orderReviewStore";
import { cartLine, currentQueries, endSession, everyWord, FakeServer, foodCart, foodOrder, foodQuote, fullAddress, onlineOrder, ORDER, QUOTE, quoteLine, RESTAURANT, show, startSession } from "./foodKit";
import { mockDevice, mockDeviceFailure, mockRouter } from "./mocks";

jest.mock("expo-router", () => jest.requireActual("./mocks").routerModule);
jest.mock("expo-secure-store", () => jest.requireActual("./mocks").secureStoreModule);
jest.mock("expo-crypto", () => jest.requireActual("./mocks").cryptoModule);
jest.mock("react-native-safe-area-context", () => jest.requireActual("./mocks").safeAreaModule);

const QUOTES = "/food/checkout/quote";
const ORDERS = "POST /food/orders";
const CONFIRM = `/food/checkout/quotes/${QUOTE}/confirm`;
let server: FakeServer;
const quotes = () => server.to(QUOTES).map(({ body }) => body);
const orders = () => server.to("/food/orders").filter(({ method }) => method === "POST");
const answer = (changes: Partial<FoodQuote> = {}) => { server.routes[QUOTES] = () => ({ data: foodQuote(changes) }); };
const outlet = (changes: object) => foodCart(undefined, { outlet: { id: RESTAURANT, name: "Example Restaurant", isListed: true, takeaway: "available", delivery: "pin_required", ...changes } });
const collection = { address: { line1: "1 Example Road", line2: null, postalCode: "411038" }, instructions: "Counter 2" };
const both = { cashOnDelivery: true, cashProblem: null, cashMaximumMinor: null, online: true };
const open = async () => {
  const screen = await show(<FoodCheckoutScreen />);
  await screen.findByTestId("food-checkout");
  return screen;
};
type Screen = Awaited<ReturnType<typeof open>>;
const isDisabled = (screen: Screen, id: string) => screen.getByTestId(id).props.accessibilityState.disabled;
const ready = (screen: Screen) => waitFor(() => expect(isDisabled(screen, "place-food-order")).toBe(false));

beforeEach(() => {
  jest.clearAllMocks();
  mockDevice.clear();
  mockDeviceFailure.current = null;
  server = new FakeServer();
  server.routes["/food/cart"] = () => ({ data: foodCart() });
  server.routes["/addresses"] = () => ({ data: [fullAddress(), fullAddress({ id: "a2", label: "Office", addressLine1: "9 Office Road", postalCode: "560001", city: "Bengaluru", isDefault: false })] });
  answer();
  server.routes[CONFIRM] = () => ({ data: foodQuote() });
  server.routes[ORDERS] = () => ({ status: 201, data: foodOrder() });
  startSession();
});
afterEach(() => {
  jest.useRealTimers();
  delete paymentHandoffs.testpay;
  endSession();
});

describe("Cash order", () => {
  it("shows address, dishes and the amounts of the server, asks first, and orders with quote and method only", async () => {
    const screen = await open();
    await ready(screen);
    expect(screen.getByText(/2 Test Lane/)).toBeTruthy();
    expect(screen.getByLabelText("Dishes, ₹180")).toBeTruthy();
    expect(screen.getByLabelText("Delivery fee, ₹35.50")).toBeTruthy();
    expect(screen.getByLabelText("Total to pay, ₹215.75")).toBeTruthy();
    expect(screen.getByText("Prices include taxes.")).toBeTruthy();
    expect(quotes()).toEqual([{ fulfilment: "delivery", addressId: "a1" }]);

    await fireEvent.press(screen.getByTestId("place-food-order"));
    expect(screen.getByText(/You pay ₹215.75 in cash when the food arrives/)).toBeTruthy();
    await fireEvent.press(screen.getByTestId("cash-no"));
    expect(screen.queryByTestId("cash-dialog")).toBeNull();
    expect(orders()).toHaveLength(0);

    await fireEvent.press(screen.getByTestId("place-food-order"));
    const send = server.hold(ORDERS);
    await fireEvent.press(screen.getByTestId("cash-yes"));
    await waitFor(() => expect(orders()).toHaveLength(1));
    // Nothing can be changed while the order is on its way.
    expect(["way-takeaway", "change-food-address", "change-dishes", "pay-cod"].map((id) => isDisabled(screen, id))).toEqual([true, true, true, true]);
    expect(screen.getByTestId("place-food-order").props.accessibilityState.busy).toBe(true);
    server.routes["/food/cart"] = () => ({ data: foodCart([]) });
    await send();
    await waitFor(() => expect(mockRouter.replace).toHaveBeenCalledWith({ pathname: "/(protected)/food/orders/[orderId]/confirmation", params: { orderId: ORDER } }));
    expect(orders().map(({ body }) => body)).toEqual([{ quoteId: QUOTE, paymentMethod: "cod" }]);
    // The empty cart of afterwards is not shown as a problem.
    expect(screen.queryByTestId("checkout-no-cart")).toBeNull();
    await waitFor(() => expect(server.to("/food/cart").length).toBeGreaterThan(1));
    // Neither the cart nor the checkout of Pooja Samagri was asked.
    expect(server.requests.map(({ path }) => path).filter((path) => !path.startsWith("/food") && path !== "/addresses")).toEqual([]);
  });

  it("orders takeaway without an address and says where to collect", async () => {
    server.routes[QUOTES] = ({ body }) => ({ data: (body as FoodQuote).fulfilment === "takeaway" ? foodQuote({ fulfilment: "takeaway", address: null, collection, deliveryFeeMinor: 0, totalMinor: 18000 }) : foodQuote() });
    const screen = await open();
    await ready(screen);
    await fireEvent.press(screen.getByTestId("way-takeaway"));
    expect(await screen.findByText("1 Example Road, 411038")).toBeTruthy();
    expect(screen.getByText("Counter 2")).toBeTruthy();
    expect(screen.queryByTestId("amount-fee")).toBeNull();
    expect(quotes().at(-1)).toEqual({ fulfilment: "takeaway" });
    await ready(screen);
    await fireEvent.press(screen.getByTestId("place-food-order"));
    expect(screen.getByText(/pay ₹180 in cash there/)).toBeTruthy();
  });

  it("never shows a street for a cloud kitchen", async () => {
    server.routes["/food/cart"] = () => ({ data: outlet({ delivery: "not_offered" }) });
    answer({ fulfilment: "takeaway", outlet: { id: RESTAURANT, name: "Cloud Kitchen", kind: "cloud_kitchen" }, address: null, collection: { address: null, instructions: null } });
    const screen = await open();
    expect(await screen.findByText(/does not show the street of a cloud kitchen/)).toBeTruthy();
    // The only way that is offered is chosen already.
    expect(quotes()).toEqual([{ fulfilment: "takeaway" }]);
    expect(isDisabled(screen, "way-delivery")).toBe(true);
  });
});

describe("Address", () => {
  it("changes the address for food only, and prices again", async () => {
    const screen = await open();
    await ready(screen);
    await fireEvent.press(screen.getByTestId("change-food-address"));
    await fireEvent.press(screen.getByTestId("food-address-a2"));
    await waitFor(() => expect(quotes().at(-1)).toEqual({ fulfilment: "delivery", addressId: "a2" }));
    expect(screen.queryByTestId("food-address-sheet")).toBeNull();
    expect(screen.getByText(/9 Office Road/)).toBeTruthy();
    expect(useOrderReviewStore.getState().selectedAddressId).toBeNull();
  });

  it("starts with an address of the PIN code that was typed for food, otherwise with that of Home", async () => {
    useFoodPinStore.setState({ typedPin: "560001", restored: true });
    let screen = await open();
    await ready(screen);
    expect(quotes()).toEqual([{ fulfilment: "delivery", addressId: "a2" }]);
    await screen.unmount();
    startSession();
    useOrderReviewStore.getState().setSelectedAddressId("a2");
    screen = await open();
    await ready(screen);
    expect(quotes().at(-1)).toEqual({ fulfilment: "delivery", addressId: "a2" });
  });

  it("asks for an address if there is none, and prices nothing before", async () => {
    server.routes["/addresses"] = () => ({ data: [] });
    const screen = await open();
    await fireEvent.press(await screen.findByTestId("food-add-address"));
    expect(mockRouter.push).toHaveBeenCalledWith("/(protected)/address-create?from=food");
    expect(quotes()).toEqual([]);
    expect(isDisabled(screen, "place-food-order")).toBe(true);
    await fireEvent.press(screen.getByTestId("way-takeaway"));
    await waitFor(() => expect(quotes()).toEqual([{ fulfilment: "takeaway" }]));
  });

  it("leaves an address that is gone and prices again with another one", async () => {
    useFoodAddressStore.getState().choose("a2");
    server.routes[QUOTES] = ({ body }) => ((body as { addressId: string }).addressId === "a2" ? { status: 404, data: { code: "address_not_found", title: "internal" } } : { data: foodQuote() });
    let calls = 0;
    const [first] = [fullAddress()];
    server.routes["/addresses"] = () => ({ data: calls++ === 0 ? [first, fullAddress({ id: "a2" })] : [first] });
    const screen = await open();
    await ready(screen);
    expect(quotes()).toEqual([{ fulfilment: "delivery", addressId: "a2" }, { fulfilment: "delivery", addressId: "a1" }]);
  });
});

describe("What stands in the way", () => {
  it.each([
    ["outlet_unavailable", /Example Restaurant is not available any more/], ["outlet_closed", /is closed at the moment/], ["outlet_not_taking_orders", /takes no orders/], ["fulfilment_not_offered", /does not deliver at the moment/],
    ["address_invalid", /no valid PIN code/], ["pin_not_served", /does not deliver to 411038/], ["items_unavailable", /Some dishes cannot be ordered/], ["minimum_not_reached", /at least ₹250/], ["something_new", /not possible at the moment/],
  ])("%s: says so, shows no total and allows no order", async (blocker, text) => {
    answer({ status: "blocked", quoteId: null, expiresAt: null, totalMinor: null, minimumOrderMinor: 25000, blockers: [blocker], items: [quoteLine(blocker === "items_unavailable" ? { problem: "dish_sold_out", unitPriceMinor: null, lineTotalMinor: null } : {})] });
    const screen = await open();
    expect(await screen.findByText(text)).toBeTruthy();
    expect(isDisabled(screen, "place-food-order")).toBe(true);
    expect(screen.queryByTestId("checkout-total")).toBeNull();
    expect(screen.queryByTestId("pay-cod")).toBeNull();
    if (blocker === "items_unavailable") expect(screen.getByText("Sold out at the moment")).toBeTruthy();
    expect(everyWord(screen)).not.toMatch(/_/);
  });

  it.each([["offline" as const, "Please check your connection."], [{ status: 429, data: {} }, "Too many requests. Please try again shortly."], [{ status: 403, data: { code: "account_not_eligible", title: "internal" } }, "Your account cannot order food at the moment."]])(
    "cannot be priced: %j", async (reply, text) => {
      server.routes[QUOTES] = () => reply;
      const screen = await open();
      expect(await screen.findByText(text)).toBeTruthy();
      expect(isDisabled(screen, "place-food-order")).toBe(true);
      expect(everyWord(screen)).not.toMatch(/internal/);
      answer();
      await fireEvent.press(screen.getByText("Try Again"));
      await ready(screen);
    });

  it("leads out of an empty and an expired cart", async () => {
    server.routes["/food/cart"] = () => ({ data: foodCart([]) });
    let screen = await show(<FoodCheckoutScreen />);
    await fireEvent.press(await screen.findByText("Find Food"));
    expect(mockRouter.dismissTo).toHaveBeenCalledWith("/(protected)/food");
    await screen.unmount();
    server.routes["/food/cart"] = () => ({ data: foodCart([cartLine()], { status: "expired" }) });
    screen = await show(<FoodCheckoutScreen />);
    await fireEvent.press(await screen.findByText("Open Food Cart"));
    expect(mockRouter.back).toHaveBeenCalled();
    expect(quotes()).toEqual([]);
  });
});

describe("Changed prices", () => {
  const changed = { status: "needs_confirmation" as const, warnings: ["price_changed", "total_changed"], previousTotalMinor: 20000, items: [quoteLine({ previousUnitPriceMinor: 8000 })] };

  it("shows both amounts and orders only after the customer has agreed to exactly this quote", async () => {
    answer(changed);
    const screen = await open();
    expect(await screen.findByText("The total has changed from ₹200 to ₹215.75.")).toBeTruthy();
    expect(screen.getByText("Price changed from ₹80 to ₹90")).toBeTruthy();
    expect(screen.queryByTestId("place-food-order")).toBeNull();
    await fireEvent.press(screen.getByTestId("agree-price"));
    await ready(screen);
    expect(server.to(CONFIRM)).toHaveLength(1);
    expect(screen.queryByTestId("food-price-changed")).toBeNull();
    expect(orders()).toHaveLength(0);
  });

  it("prices again if it has changed once more in the meantime", async () => {
    answer(changed);
    const screen = await open();
    await screen.findByTestId("agree-price");
    server.routes[CONFIRM] = () => ({ status: 409, data: { code: "food_quote_changed", title: "internal" } });
    answer({ ...changed, totalMinor: 30000 });
    await fireEvent.press(screen.getByTestId("agree-price"));
    expect(await screen.findByText("The total has changed from ₹200 to ₹300.")).toBeTruthy();
    expect(screen.getByTestId("agree-price")).toBeTruthy();
    expect(orders()).toHaveLength(0);
  });

  it("prices again when the quote ends, without a word if nothing has changed", async () => {
    jest.useFakeTimers();
    answer({ expiresAt: new Date(Date.now() + 60_000).toISOString() });
    const screen = await open();
    await ready(screen);
    await act(async () => jest.advanceTimersByTime(59_000));
    expect(quotes()).toHaveLength(1);
    answer(changed);
    await act(async () => jest.advanceTimersByTime(2_000));
    expect(await screen.findByTestId("agree-price")).toBeTruthy();
    expect(quotes()).toHaveLength(2);
  });

  it("does not ask without end if the clock of the device is wrong", async () => {
    jest.useFakeTimers();
    answer({ expiresAt: "2020-01-01T00:00:00Z" });
    const screen = await open();
    await ready(screen);
    await act(async () => jest.advanceTimersByTime(29_000));
    expect(quotes()).toHaveLength(1);
  });
});

describe("Payment method", () => {
  it.each([["cod_not_offered", null, "Example Restaurant takes no cash"], ["cod_limit_exceeded", 20000, "Only for orders up to ₹200"]])("without cash because of %s allows no order", async (cashProblem, cashMaximumMinor, text) => {
    answer({ payment: { cashOnDelivery: false, cashProblem, cashMaximumMinor, online: false } });
    const screen = await open();
    expect(await screen.findByText(text)).toBeTruthy();
    expect(screen.getByTestId("no-payment")).toBeTruthy();
    expect(screen.getByText("Not available yet")).toBeTruthy();
    expect(isDisabled(screen, "place-food-order")).toBe(true);
  });

  it("offers no online payment without a provider in the app, whatever the server says", async () => {
    answer({ payment: { ...both, cashOnDelivery: false, cashProblem: "cod_not_offered" } });
    const screen = await open();
    await screen.findByTestId("no-payment");
    expect(isDisabled(screen, "pay-online")).toBe(true);
    expect(Object.keys(paymentHandoffs)).toEqual([]);
  });

  it("lets the customer choose between two, and leads an online order to its payment without saying that it is placed", async () => {
    paymentHandoffs.testpay = async () => undefined;
    answer({ payment: both });
    server.routes[ORDERS] = () => ({ status: 201, data: onlineOrder() });
    const screen = await open();
    expect(await screen.findByText("Choose How to Pay")).toBeTruthy();
    expect(isDisabled(screen, "place-food-order")).toBe(true);
    await fireEvent.press(screen.getByTestId("pay-online"));
    await fireEvent.press(screen.getByTestId("place-food-order"));
    await waitFor(() => expect(mockRouter.replace).toHaveBeenCalledWith({ pathname: "/(protected)/food/orders/[orderId]/payment", params: { orderId: ORDER } }));
    expect(orders().map(({ body }) => body)).toEqual([{ quoteId: QUOTE, paymentMethod: "online" }]);
    expect(everyWord(screen)).not.toMatch(/received|placed|paid/i);
  });
});

describe("An order that is refused or unclear", () => {
  const order = async (screen: Screen) => {
    await ready(screen);
    await fireEvent.press(screen.getByTestId("place-food-order"));
    await fireEvent.press(screen.getByTestId("cash-yes"));
  };

  it.each([["food_quote_changed", /Something has changed/], ["food_orders_disabled", /cannot be ordered yet/], ["cod_limit_exceeded", /too large for cash/], ["address_incomplete", /address is incomplete/], ["something_new", /Your order could not be placed/]])(
    "%s: says why, prices again and stays here", async (code, text) => {
      server.routes[ORDERS] = () => ({ status: 409, data: { code, title: "internal" } });
      const screen = await open();
      await order(screen);
      expect(await screen.findByText(text)).toBeTruthy();
      await waitFor(() => expect(quotes()).toHaveLength(2));
      expect(mockRouter.replace).not.toHaveBeenCalled();
      expect(everyWord(screen)).not.toMatch(/internal/);
      await ready(screen);
    });

  it("without an answer asks only to repeat, and never makes a new quote for a second order", async () => {
    server.routes[ORDERS] = () => "offline";
    const screen = await open();
    await order(screen);
    expect(await screen.findByTestId("open-food-order")).toBeTruthy();
    expect(screen.queryByTestId("place-food-order")).toBeNull();
    expect(quotes()).toHaveLength(1);
    await fireEvent.press(screen.getByTestId("open-food-order-list"));
    expect(mockRouter.push).toHaveBeenCalledWith("/(protected)/food/orders");
    server.routes[ORDERS] = () => ({ status: 201, data: foodOrder() });
    await fireEvent.press(screen.getByTestId("open-food-order-again"));
    await waitFor(() => expect(mockRouter.replace).toHaveBeenCalledTimes(1));
    expect(orders()[1].key).toBe(orders()[0].key);
  });

  it("finds an open order after a restart before anything else, and shows the checkout again if it does not exist", async () => {
    server.routes[ORDERS] = () => "offline";
    let screen = await open();
    await order(screen);
    await screen.findByTestId("open-food-order");
    await screen.unmount();
    useFoodPlacing.setState({ customerId: null, restore: "loading", attempt: null, sending: false });
    screen = await show(<FoodCheckoutScreen />);
    await screen.findByTestId("open-food-order");
    server.routes[ORDERS] = () => ({ status: 409, data: { code: "food_quote_expired" } });
    await fireEvent.press(screen.getByTestId("open-food-order-again"));
    expect(await screen.findByText(/Something has changed/)).toBeTruthy();
    await ready(screen);
    expect(mockDevice.size).toBe(0);
  });

  it("opens the list for an order that was sent before, and says if the device keeps nothing", async () => {
    server.routes[ORDERS] = () => ({ status: 409, data: { code: "idempotency_conflict" } });
    const screen = await open();
    await order(screen);
    await waitFor(() => expect(mockRouter.replace).toHaveBeenCalledWith("/(protected)/food/orders"));
    mockDeviceFailure.current = "write";
    await order(screen);
    expect(await screen.findByText(/Nothing was ordered/)).toBeTruthy();
    expect(orders()).toHaveLength(1);
  });

  it("does not open the checkout while the device cannot say whether an order is open", async () => {
    mockDeviceFailure.current = "read";
    const screen = await show(<FoodCheckoutScreen />);
    await screen.findByTestId("checkout-restore-error");
    expect(quotes()).toEqual([]);
    mockDeviceFailure.current = null;
    await fireEvent.press(screen.getByText("Try Again"));
    await screen.findByTestId("food-checkout");
    expect(currentQueries()).toBeTruthy();
  });
});
