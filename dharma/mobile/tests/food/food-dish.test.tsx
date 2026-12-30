import React from "react";
import { act, fireEvent, within } from "@testing-library/react-native";

import FoodDishScreen from "../../app/(protected)/food/[outletId]/items/[itemId]";
import { FOOD_REFRESH_MS } from "../../src/features/food/useFood";
import { dish, dishDetails, endSession, FakeServer, picture, RESTAURANT, show, startSession, THALI } from "./foodKit";
import { mockDevice, mockParams, mockRouter } from "./mocks";

jest.mock("expo-router", () => jest.requireActual("./mocks").routerModule);
jest.mock("expo-secure-store", () => jest.requireActual("./mocks").secureStoreModule);
jest.mock("react-native-safe-area-context", () => jest.requireActual("./mocks").safeAreaModule);
jest.mock("../../src/features/samagri/productImages", () => ({ getLocalProductImage: () => undefined }));

const PATH = `/food/outlets/${RESTAURANT}/menu/items/${THALI}`;
const size = (id: string, priceMinor: number, isSoldOut = false) => ({ id, name: id, priceMinor, isSoldOut });
const full = dishDetails({
  dish: dish({ priceMinor: null, sizes: [size("Regular", 12000), size("Large", 18000), size("Family", 30000, true)], hasAddOns: true, imageUrl: picture(RESTAURANT, THALI) }),
  addOnGroups: [
    { id: "bread", name: "Bread", minChoices: 1, maxChoices: 1, addOns: [size("Roti", 0), size("Naan", 4000)] },
    { id: "extras", name: "Extras", minChoices: 0, maxChoices: 2, addOns: [size("Papad", 0), size("Pickle", 1050), size("Curd", 2000), size("Salad", 1500, true)] },
  ],
});
let server: FakeServer;
type Screen = Awaited<ReturnType<typeof show>>;
const state = (screen: Screen, id: string) => screen.getByTestId(id).props.accessibilityState;
const total = (screen: Screen) => screen.getByTestId("preview-price").props.children;

beforeEach(() => {
  jest.clearAllMocks();
  mockDevice.clear();
  mockParams.current = { outletId: RESTAURANT, itemId: THALI };
  server = new FakeServer();
  server.routes[PATH] = () => ({ data: full });
  startSession();
});
afterEach(() => {
  jest.useRealTimers();
  endSession();
});

describe("Dish", () => {
  it("shows a simple dish with its price, without choices", async () => {
    server.routes[PATH] = () => ({ data: dishDetails() });
    const send = server.hold(PATH);
    const screen = await show(<FoodDishScreen />);
    expect(screen.getByTestId("dish-loading")).toBeTruthy();
    await send();
    expect(await screen.findByText("Example Thali")).toBeTruthy();
    expect(screen.getByTestId("dish-price").props.children).toBe("₹90");
    expect(screen.getByText("Vegetarian")).toBeTruthy();
    expect(screen.getByText(/own statement\. Dharma does not certify/)).toBeTruthy();
    expect(screen.queryByTestId("price-preview")).toBeNull();
    expect(screen.getByTestId("food-placeholder")).toBeTruthy();
    expect(screen.queryByText(/egg|meat|certified by/i)).toBeNull();
  });

  it("shows every size with its full price, the rules of each group, free add-ons and what is sold out", async () => {
    const screen = await show(<FoodDishScreen />);
    await screen.findByText("From ₹120");
    for (const label of ["Regular, ₹120", "Large, ₹180", "Family, ₹300, sold out", "Roti, Free", "Naan, + ₹40", "Papad, Free", "Pickle, + ₹10.50", "Salad, + ₹15, sold out"]) expect(screen.getByLabelText(label)).toBeTruthy();
    expect(screen.getByText("Required · choose 1")).toBeTruthy();
    expect(screen.getByText("Optional · choose up to 2")).toBeTruthy();
    expect(screen.getByTestId("food-photo").props.source.uri).toMatch(/&size=large$/);
  });

  it("lets the customer try sizes and add-ons within the rules, and keeps nothing", async () => {
    const screen = await show(<FoodDishScreen />);
    await screen.findByText("From ₹120");
    expect(total(screen)).toBe("–");
    // The button under the dish names the first of them too.
    expect(within(screen.getByTestId("price-preview")).getByText("Choose a size")).toBeTruthy();
    expect(screen.getByText("Choose 1 more: Bread")).toBeTruthy();
    for (const id of ["size-Large", "addon-Roti", "addon-Naan", "addon-Pickle", "addon-Curd"]) await fireEvent.press(screen.getByTestId(id));
    expect(total(screen)).toBe("₹250.50");
    expect([state(screen, "addon-Roti").checked, state(screen, "addon-Naan").checked]).toEqual([false, true]);
    // Two of two are chosen, so a third is not possible.
    expect(state(screen, "addon-Papad").disabled).toBe(true);
    expect(state(screen, "addon-Salad").disabled).toBe(true);
    expect(state(screen, "size-Family").disabled).toBe(true);
    await fireEvent.press(screen.getByTestId("addon-Curd"));
    expect(state(screen, "addon-Papad").disabled).toBe(false);
    expect(screen.queryByText(/^Choose/)).toBeNull();
    expect(mockDevice.size).toBe(0);
    expect(server.requests.map(({ method, path }) => `${method} ${path}`).sort()).toEqual(["GET /food/cart", `GET ${PATH}`]);
  });

  // Ordering starts in the food cart (phase 4E).
  it("offers the food cart, but nothing that looks like ordering", async () => {
    const screen = await show(<FoodDishScreen />);
    await screen.findByTestId("add-button");
    expect(screen.queryByText(/coming soon/i)).toBeNull();
    expect(screen.queryAllByText(/order now|checkout|buy|pay/i)).toHaveLength(0);
    expect(screen.queryAllByLabelText(/checkout|buy|pay/i)).toHaveLength(0);
  });

  it("greys a dish that is sold out and shows no price for choices", async () => {
    server.routes[PATH] = () => ({ data: { ...full, dish: { ...full.dish, isSoldOut: true, sizes: full.dish.sizes.map((item) => ({ ...item, isSoldOut: true })) } } });
    const screen = await show(<FoodDishScreen />);
    expect((await screen.findAllByText("Sold out")).length).toBeGreaterThan(3);
    expect(screen.queryByTestId("price-preview")).toBeNull();
  });

  it("forgets a marked size when it is sold out in newer data", async () => {
    jest.useFakeTimers();
    const screen = await show(<FoodDishScreen />);
    await act(async () => { await jest.advanceTimersByTimeAsync(100); });
    await fireEvent.press(screen.getByTestId("size-Regular"));
    expect(total(screen)).toBe("₹120");
    server.routes[PATH] = () => ({ data: { ...full, dish: { ...full.dish, sizes: [size("Regular", 12000, true), size("Large", 18000)] } } });
    await act(async () => { await jest.advanceTimersByTimeAsync(FOOD_REFRESH_MS + 100); });
    expect(total(screen)).toBe("–");
  });

  it("says that a dish has disappeared, and tells failures apart", async () => {
    server.routes[PATH] = () => ({ status: 404, data: { code: "menu_item_not_found" } });
    const screen = await show(<FoodDishScreen />);
    expect(await screen.findByText("Not on the menu any more")).toBeTruthy();
    await fireEvent.press(screen.getByText("Back to the Menu"));
    expect(mockRouter.back).toHaveBeenCalled();
  });

  it("offers to try again after a failure of the server", async () => {
    server.routes[PATH] = () => ({ status: 503, data: { title: "internal detail" } });
    const screen = await show(<FoodDishScreen />);
    expect(await screen.findByText("Please try again in a moment.", {}, { timeout: 3000 })).toBeTruthy();
    expect(screen.queryByText(/internal/)).toBeNull();
    server.routes[PATH] = () => ({ data: full });
    await fireEvent.press(screen.getByText("Try Again"));
    expect(await screen.findByText("Example Thali")).toBeTruthy();
  });
});
