import React from "react";
import { QueryClientProvider } from "@tanstack/react-query";
import { act, fireEvent, waitFor } from "@testing-library/react-native";

import FoodCartScreen from "../../app/(protected)/food/cart";
import FoodDishScreen from "../../app/(protected)/food/[outletId]/items/[itemId]";
import { FOOD_REFRESH_MS } from "../../src/features/food/useFood";
import { cartLine, currentQueries, dish, dishDetails, endSession, everyWord, FakeServer, foodCart, RESTAURANT, show, startSession, THALI } from "./foodKit";
import { mockDevice, mockParams, mockRouter } from "./mocks";

jest.mock("expo-router", () => jest.requireActual("./mocks").routerModule);
jest.mock("expo-secure-store", () => jest.requireActual("./mocks").secureStoreModule);
jest.mock("react-native-safe-area-context", () => jest.requireActual("./mocks").safeAreaModule);
jest.mock("../../src/features/samagri/productImages", () => ({ getLocalProductImage: () => undefined }));

const DISH = `/food/outlets/${RESTAURANT}/menu/items/${THALI}`;
const ADD = "POST /food/cart/items";
const option = (id: string, priceMinor: number) => ({ id, name: id, priceMinor, isSoldOut: false });
let server: FakeServer;
const changes = () => server.requests.filter(({ method }) => method !== "GET").map(({ method, path, body }) => [method, path, body]);
const conflict = (version: number, itemCount: number, isExpired = false) => ({
  status: 409, data: { code: isExpired ? "food_cart_expired" : "food_cart_outlet_conflict", title: "internal title", cart: { version, outletId: "o", outletName: "First Kitchen", itemCount, isExpired } },
});

beforeEach(() => {
  jest.clearAllMocks();
  mockDevice.clear();
  mockParams.current = { outletId: RESTAURANT, itemId: THALI };
  server = new FakeServer();
  server.routes[DISH] = () => ({ data: dishDetails() });
  startSession();
});
afterEach(() => {
  jest.useRealTimers();
  endSession();
});

describe("Adding a dish", () => {
  it("sends only ids and the quantity, and shows the cart of the server", async () => {
    server.routes[DISH] = () => ({
      data: dishDetails({
        dish: dish({ priceMinor: null, sizes: [option("Regular", 12000), option("Large", 18000)], hasAddOns: true }),
        addOnGroups: [{ id: "bread", name: "Bread", minChoices: 1, maxChoices: 1, addOns: [option("Roti", 0), option("Naan", 4000)] }],
      }),
    });
    server.routes[ADD] = () => ({ data: foodCart([cartLine({ quantity: 3, lineTotalMinor: 66000 })]) });
    const screen = await show(<FoodDishScreen />);
    const button = await screen.findByTestId("add-button");
    expect(screen.queryByTestId("food-cart-bar")).toBeNull();
    expect(button.props.accessibilityState.disabled).toBe(true);
    expect(button).toHaveTextContent("Choose a size");
    await fireEvent.press(screen.getByTestId("size-Large"));
    expect(screen.getByTestId("add-button")).toHaveTextContent("Choose 1 more: Bread");
    await fireEvent.press(screen.getByTestId("addon-Naan"));
    await fireEvent.press(screen.getByLabelText("One more"));
    await fireEvent.press(screen.getByLabelText("One more"));
    const send = server.hold(ADD);
    await fireEvent.press(screen.getByTestId("add-button"));
    expect(screen.getByTestId("add-button").props.accessibilityState.busy).toBe(true);
    // A second tap does nothing.
    await fireEvent.press(screen.getByTestId("add-button"));
    await waitFor(() => expect(changes()).toHaveLength(1));
    await send();
    expect(await screen.findByText("Example Thali is in your food cart.")).toBeTruthy();
    expect(changes()).toEqual([["POST", "/food/cart/items", { outletId: RESTAURANT, itemId: THALI, sizeId: "Large", addOnIds: ["Naan"], quantity: 3 }]]);
    expect(screen.getByLabelText("View food cart, 3 items · ₹660, Example Restaurant")).toBeTruthy();
    expect(screen.getByTestId("add-quantity").props.children).toBe(1);
    await fireEvent.press(screen.getByTestId("food-cart-bar"));
    expect(mockRouter.push).toHaveBeenCalledWith("/(protected)/food/cart");
  });

  it("adds once for two quick taps", async () => {
    server.routes[ADD] = () => ({ data: foodCart() });
    const send = server.hold(ADD);
    const screen = await show(<FoodDishScreen />);
    const button = await screen.findByTestId("add-button");
    await act(async () => {
      button.props.onClick({ stopPropagation: () => {}, nativeEvent: {} });
      button.props.onClick({ stopPropagation: () => {}, nativeEvent: {} });
    });
    await waitFor(() => expect(changes()).toHaveLength(1));
    await send();
    await screen.findByTestId("add-message");
    expect(changes()).toHaveLength(1);
  });

  it("asks before the cart of another place is replaced, and sends the version only after a yes", async () => {
    server.routes[ADD] = () => conflict(7, 3);
    const screen = await show(<FoodDishScreen />);
    await fireEvent.press(await screen.findByTestId("add-button"));
    expect(await screen.findByText("Replace your food cart?")).toBeTruthy();
    expect(screen.getByText(/3 items from First Kitchen/)).toBeTruthy();
    await fireEvent.press(screen.getByTestId("replace-no"));
    expect(screen.queryByTestId("replace-dialog")).toBeNull();
    expect(changes()).toHaveLength(1);

    await fireEvent.press(screen.getByTestId("add-button"));
    await screen.findByTestId("replace-dialog");
    // The cart has changed on another device in the meantime, so the customer is asked about the new one.
    server.routes[ADD] = () => conflict(8, 4);
    await fireEvent.press(screen.getByTestId("replace-yes"));
    expect(await screen.findByText(/4 items from First Kitchen/)).toBeTruthy();
    server.routes[ADD] = () => ({ data: foodCart() });
    await fireEvent.press(screen.getByTestId("replace-yes"));
    expect(await screen.findByText("Example Thali is in your food cart.")).toBeTruthy();
    expect(screen.queryByTestId("replace-dialog")).toBeNull();
    expect(changes().map(([, , body]) => (body as { replaceVersion?: number }).replaceVersion)).toEqual([undefined, undefined, 7, 8]);
  });

  it("asks before a new cart takes the place of an expired one", async () => {
    server.routes[ADD] = () => conflict(2, 1, true);
    const screen = await show(<FoodDishScreen />);
    await fireEvent.press(await screen.findByTestId("add-button"));
    expect(await screen.findByText("Your food cart has expired")).toBeTruthy();
    expect(screen.getByText(/1 item from First Kitchen/)).toBeTruthy();
    expect(screen.getByText("Start New Cart")).toBeTruthy();
  });

  it.each([
    [{ status: 409, data: { code: "dish_sold_out" } }, "This dish is sold out."],
    [{ status: 409, data: { code: "outlet_closed" } }, "This restaurant or kitchen is closed at the moment."],
    [{ status: 422, data: { code: "something_new", title: "internal title" } }, "The food cart could not be changed. Please try again."],
    [{ status: 503, data: { code: "food_cart_outcome_unknown", title: "internal title" } }, "We could not confirm the change. Please check your food cart before you try again."],
    ["offline" as const, "We could not confirm the change. Please check your food cart before you try again."],
  ])("says what is wrong and reads the cart again: %j", async (answer, text) => {
    server.routes[ADD] = () => answer;
    const screen = await show(<FoodDishScreen />);
    await fireEvent.press(await screen.findByTestId("add-button"));
    expect(await screen.findByText(text)).toBeTruthy();
    expect(everyWord(screen)).not.toMatch(/internal/);
    // Never sent twice by itself: the dish could be in the cart already.
    expect(changes()).toHaveLength(1);
    await waitFor(() => expect(server.to("/food/cart").length).toBe(2));
  });

  it("offers no button for a dish that is sold out", async () => {
    server.routes[DISH] = () => ({ data: dishDetails({ dish: dish({ isSoldOut: true }) }) });
    const screen = await show(<FoodDishScreen />);
    await screen.findByText("Example Thali");
    expect(screen.queryByTestId("add-button")).toBeNull();
  });
});

describe("Food cart", () => {
  const CART = "/food/cart";

  it("shows loading, then the dishes with the amounts of the server", async () => {
    // Amounts that no calculation in the app could give.
    server.routes[CART] = () => ({ data: foodCart([cartLine({ sizeId: "s", sizeName: "Full", addOns: [{ id: "a", name: "Naan" }, { id: "b", name: "Curd" }], lineTotalMinor: 12345 })], { subtotalMinor: 67890 }) });
    const send = server.hold(CART);
    const screen = await show(<FoodCartScreen />);
    expect(screen.getByTestId("food-cart-loading")).toBeTruthy();
    await send();
    expect(await screen.findByText("Full · Naan · Curd")).toBeTruthy();
    expect(screen.getByText("Example Restaurant · 2 items")).toBeTruthy();
    expect(screen.getByTestId("food-line-total-line-1").props.children).toBe("₹123.45");
    expect(screen.getByTestId("food-subtotal").props.children).toBe("₹678.90");
    expect(screen.queryByText(/coming soon/i)).toBeNull();
    await fireEvent.press(screen.getByTestId("food-to-checkout"));
    expect(mockRouter.push).toHaveBeenCalledWith("/(protected)/food/checkout");
  });

  it("asks the server again when it is opened, even if the bar has just loaded the cart", async () => {
    server.routes[CART] = () => ({ data: foodCart() });
    const screen = await show(<FoodDishScreen />);
    await screen.findByTestId("food-cart-bar");
    server.routes[CART] = () => ({ data: foodCart([cartLine({ unitPriceMinor: 9500, previousUnitPriceMinor: 9000, lineTotalMinor: 9500 })]) });
    await screen.rerender(<QueryClientProvider client={currentQueries()}><FoodCartScreen /></QueryClientProvider>);
    expect(await screen.findByText("Price changed from ₹90 to ₹95")).toBeTruthy();
  });

  it("changes a quantity, removes a dish and empties the cart after a question", async () => {
    server.routes[CART] = () => ({ data: foodCart() });
    server.routes["PUT /food/cart/items/line-1"] = () => ({ data: foodCart([cartLine({ quantity: 3, lineTotalMinor: 27000 })]) });
    server.routes["DELETE /food/cart/items/line-1"] = () => ({ data: foodCart([]) });
    const screen = await show(<FoodCartScreen />);
    const send = server.hold("PUT /food/cart/items/line-1");
    await fireEvent.press(await screen.findByLabelText("Increase Example Thali"));
    // One change at a time.
    await waitFor(() => expect(screen.getByLabelText("Decrease Example Thali").props.accessibilityState.disabled).toBe(true));
    expect(screen.getByLabelText("Remove Example Thali").props.accessibilityState.disabled).toBe(true);
    await waitFor(() => expect(changes()).toHaveLength(1));
    await send();
    await waitFor(() => expect(screen.getByTestId("food-subtotal").props.children).toBe("₹270"));

    await fireEvent.press(screen.getByTestId("empty-food-cart"));
    expect(screen.getByText(/Your Pooja Samagri cart stays as it is/)).toBeTruthy();
    await fireEvent.press(screen.getByTestId("empty-no"));
    expect(changes()).toHaveLength(1);
    await fireEvent.press(screen.getByLabelText("Remove Example Thali"));
    expect(await screen.findByText("Your food cart is empty")).toBeTruthy();
    expect(changes()).toEqual([["PUT", "/food/cart/items/line-1", { quantity: 3 }], ["DELETE", "/food/cart/items/line-1", undefined]]);
    await fireEvent.press(screen.getByText("Find Food"));
    expect(mockRouter.dismissTo).toHaveBeenCalledWith("/(protected)/food");
  });

  it("empties the cart after a yes", async () => {
    server.routes[CART] = () => ({ data: foodCart() });
    server.routes["DELETE /food/cart"] = () => ({ data: foodCart([]) });
    const screen = await show(<FoodCartScreen />);
    await fireEvent.press(await screen.findByTestId("empty-food-cart"));
    await fireEvent.press(screen.getByTestId("empty-yes"));
    expect(await screen.findByText("Your food cart is empty")).toBeTruthy();
    expect(changes()).toEqual([["DELETE", "/food/cart", undefined]]);
  });

  it("names what cannot be ordered and what costs more, and lets the customer remove it", async () => {
    server.routes[CART] = () => ({
      data: foodCart([
        cartLine({ problem: "dish_unavailable", unitPriceMinor: null, lineTotalMinor: null }),
        cartLine({ id: "line-2", name: "Samosa", unitPriceMinor: 2500, previousUnitPriceMinor: 2000, lineTotalMinor: 5000 }),
        cartLine({ id: "line-3", name: "Lassi", problem: "a_new_reason", unitPriceMinor: null, lineTotalMinor: null }),
      ]),
    });
    const screen = await show(<FoodCartScreen />);
    expect(await screen.findByText("Not on the menu any more. Please remove it.")).toBeTruthy();
    expect(screen.getByText("Cannot be ordered at the moment")).toBeTruthy();
    expect(screen.getByText("Price changed from ₹20 to ₹25")).toBeTruthy();
    expect(screen.getByText("Without the dishes that cannot be ordered.")).toBeTruthy();
    expect(screen.getByTestId("food-line-total-line-1").props.children).toBe("–");
    expect(screen.getByLabelText("Increase Example Thali").props.accessibilityState.disabled).toBe(true);
    expect(screen.getByLabelText("Decrease Example Thali").props.accessibilityState.disabled).toBe(false);
    expect(screen.getByLabelText("Remove Example Thali").props.accessibilityState.disabled).toBe(false);
  });

  it.each([
    [{ isListed: false, takeaway: "not_taking_orders", delivery: "not_taking_orders" }, "Example Restaurant is not available any more."],
    [{ isListed: true, takeaway: "not_offered", delivery: "closed" }, "Example Restaurant is closed at the moment."],
    [{ isListed: true, takeaway: "not_taking_orders", delivery: "not_offered" }, "Example Restaurant takes no orders at the moment."],
  ])("says that the outlet takes no orders: %j", async (state, text) => {
    server.routes[CART] = () => ({ data: foodCart(undefined, { outlet: { id: RESTAURANT, name: "Example Restaurant", ...state } }) });
    const screen = await show(<FoodCartScreen />);
    expect(await screen.findByText(text)).toBeTruthy();
    expect(screen.queryByTestId("more-dishes") === null).toBe(!state.isListed);
  });

  it("shows an expired cart without any change but a new start", async () => {
    server.routes[CART] = () => ({ data: foodCart(undefined, { status: "expired", isReady: false }) });
    server.routes["DELETE /food/cart"] = () => ({ data: foodCart([]) });
    const screen = await show(<FoodCartScreen />);
    expect(await screen.findByText(/This cart has expired/)).toBeTruthy();
    expect(screen.getByText("Example Thali")).toBeTruthy();
    expect(screen.queryByLabelText(/^(Increase|Decrease|Remove)/)).toBeNull();
    expect(screen.queryByTestId("food-subtotal")).toBeNull();
    await fireEvent.press(screen.getByTestId("new-food-cart"));
    await waitFor(() => expect(mockRouter.dismissTo).toHaveBeenCalledWith("/(protected)/food"));
  });

  it("notices on the open screen that the cart has expired", async () => {
    jest.useFakeTimers();
    server.routes[CART] = () => ({ data: foodCart() });
    const screen = await show(<FoodCartScreen />);
    await act(async () => { await jest.advanceTimersByTimeAsync(100); });
    expect(screen.getByLabelText("Increase Example Thali")).toBeTruthy();
    server.routes[CART] = () => ({ data: foodCart(undefined, { status: "expired" }) });
    await act(async () => { await jest.advanceTimersByTimeAsync(FOOD_REFRESH_MS + 100); });
    expect(screen.getByTestId("food-cart-expired")).toBeTruthy();
  });

  it("shows the present cart after a refusal", async () => {
    server.routes[CART] = () => ({ data: foodCart() });
    server.routes["PUT /food/cart/items/line-1"] = () => ({ status: 404, data: { code: "food_cart_item_not_found" } });
    const screen = await show(<FoodCartScreen />);
    await screen.findByLabelText("Increase Example Thali");
    server.routes[CART] = () => ({ data: foodCart([cartLine({ id: "line-9", name: "Samosa" })]) });
    await fireEvent.press(screen.getByLabelText("Increase Example Thali"));
    expect(await screen.findByText("This dish is no longer in your food cart.")).toBeTruthy();
    expect(await screen.findByText("Samosa")).toBeTruthy();
  });

  it("offers to try again, and keeps the old cart with a note if it cannot be renewed", async () => {
    server.routes[CART] = () => "offline";
    const screen = await show(<FoodCartScreen />);
    expect(await screen.findByText("Please check your connection.", {}, { timeout: 5000 })).toBeTruthy();
    server.routes[CART] = () => ({ data: foodCart() });
    await fireEvent.press(screen.getByText("Try Again"));
    expect(await screen.findByText("Example Thali")).toBeTruthy();
    server.routes[CART] = () => ({ status: 503 });
    await act(async () => { await currentQueries().refetchQueries({ queryKey: ["food", "cart"] }); });
    expect(await screen.findByTestId("food-stale")).toBeTruthy();
    expect(screen.getByText("Example Thali")).toBeTruthy();
  });

  it("never touches the cart of Pooja Samagri", async () => {
    server.routes[CART] = () => ({ data: foodCart() });
    const screen = await show(<FoodCartScreen />);
    await screen.findByText("Example Thali");
    expect(server.to("/cart")).toHaveLength(0);
    expect(currentQueries().getQueryData(["cart"])).toBeUndefined();
  });
});
