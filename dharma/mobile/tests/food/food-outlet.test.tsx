import React from "react";
import { Platform } from "react-native";
import { act, fireEvent, waitFor, within } from "@testing-library/react-native";

import FoodOutletScreen from "../../app/(protected)/food/[outletId]/index";
import type { FoodOutletDetails } from "../../src/api/food";
import { useFoodPinStore } from "../../src/features/food/pinStore";
import { FOOD_REFRESH_MS } from "../../src/features/food/useFood";
import { dish, endSession, everyWord, FakeServer, KITCHEN, menuOf, outletDetails, picture, RESTAURANT, RICE, show, startSession, THALI } from "./foodKit";
import { mockDevice, mockParams, mockRouter } from "./mocks";

jest.mock("expo-router", () => jest.requireActual("./mocks").routerModule);
jest.mock("expo-secure-store", () => jest.requireActual("./mocks").secureStoreModule);
jest.mock("react-native-safe-area-context", () => jest.requireActual("./mocks").safeAreaModule);
jest.mock("../../src/features/samagri/productImages", () => ({ getLocalProductImage: () => undefined }));

const path = (id: string) => `/food/outlets/${id}`;
const size = (id: string, priceMinor: number, isSoldOut = false) => ({ id, name: id, priceMinor, isSoldOut });
let server: FakeServer;
/** The words of one line, without its icon. */
const words = (screen: Awaited<ReturnType<typeof show>>, testID: string) => within(screen.getByTestId(testID)).getByText(/./).props.children;

beforeEach(() => {
  jest.clearAllMocks();
  mockDevice.clear();
  mockParams.current = { outletId: RESTAURANT };
  server = new FakeServer();
  server.routes[path(RESTAURANT)] = () => ({ data: outletDetails() });
  server.routes[`${path(RESTAURANT)}/menu`] = () => ({
    data: menuOf(RESTAURANT, [
      ["Thalis", [dish({ priceMinor: null, sizes: [size("Regular", 12000), size("Large", 18000, true)], hasAddOns: true, imageUrl: picture(RESTAURANT, THALI) })]],
      ["Rice", [dish({ id: RICE, name: "Example Curd Rice", description: null, isSoldOut: true })]],
    ]),
  });
  startSession();
});
afterEach(() => {
  jest.restoreAllMocks();
  jest.useRealTimers();
  endSession();
});

describe("Outlet: details", () => {
  it("never lets the phone take rows out of the menu list, neither while it loads nor after it", async () => {
    // With a change of this setting when the menu arrives, the app crashed on Android. Only a phone shows the crash.
    jest.replaceProperty(Platform, "OS", "android");
    const sendMenu = server.hold(`${path(RESTAURANT)}/menu`);
    const screen = await show(<FoodOutletScreen />);
    await screen.findByText("Restaurant · Pune, Maharashtra");
    expect(screen.getByTestId("outlet-scroll").props.removeClippedSubviews).toBe(false);
    await sendMenu();
    await screen.findByText("Example Thali");
    expect(screen.getByTestId("outlet-scroll").props.removeClippedSubviews).toBe(false);
  });

  it("shows a restaurant with address, hours, licence and services, and says that nothing can be ordered", async () => {
    const send = server.hold(path(RESTAURANT));
    const screen = await show(<FoodOutletScreen />);
    expect(screen.getByTestId("outlet-loading")).toBeTruthy();
    await send();
    expect(await screen.findByText("Restaurant · Pune, Maharashtra")).toBeTruthy();
    expect(screen.getByLabelText("Address: 1 Example Road, Pune, Maharashtra 411038")).toBeTruthy();
    expect(screen.getByLabelText("FSSAI licence: 10012345678901")).toBeTruthy();
    expect([words(screen, "outlet-opening"), words(screen, "outlet-takeaway"), words(screen, "outlet-delivery"), words(screen, "outlet-dine-in")]).toEqual(["Open now", "Takeaway available", "Add your PIN code to check delivery", "Dine-in"]);
    expect(screen.queryByText(/coming soon/i)).toBeNull();
    expect(screen.queryByTestId("outlet-hours")).toBeNull();
    await fireEvent.press(screen.getByTestId("toggle-hours"));
    expect(screen.getByLabelText("Monday: 6:00 pm – 1:00 am")).toBeTruthy();
    expect(screen.getByLabelText("Tuesday: Closed")).toBeTruthy();
    expect(screen.queryAllByText(/add to cart|order now|checkout|buy|book/i)).toHaveLength(0);
  });

  it("shows only city and state of a cloud kitchen, even if the server sent more by mistake", async () => {
    mockParams.current = { outletId: KITCHEN };
    const leaking = { ...outletDetails({ id: KITCHEN, name: "Zesty Kitchen", kind: "cloud_kitchen", address: { line1: "7 Secret Lane", line2: "Back door", postalCode: "411099" } }), phone: "+912012345678", email: "a@b.in", latitude: 18.507, longitude: 73.807, reviewNote: "late papers" };
    server.routes[path(KITCHEN)] = () => ({ data: leaking as FoodOutletDetails });
    server.routes[`${path(KITCHEN)}/menu`] = () => ({ data: menuOf(KITCHEN, [["Thalis", [dish()]]]) });
    const screen = await show(<FoodOutletScreen />);
    expect(await screen.findByText("Cloud kitchen · Pune, Maharashtra")).toBeTruthy();
    await screen.findByText("Example Thali");
    expect(screen.queryByTestId("outlet-address")).toBeNull();
    expect(everyWord(screen)).not.toMatch(/Secret|Back door|411099|2012345678|a@b|18\.507|73\.807|late papers/);
  });

  it("asks the serviceability endpoint for the PIN code, and only that again after a change", async () => {
    useFoodPinStore.setState({ typedPin: "411038" });
    server.routes[`${path(RESTAURANT)}/serviceability`] = ({ query }) => ({ data: { pin: query.slice(4), takeaway: "available", delivery: query === "pin=560001" ? "available" : "pin_not_served" } });
    const screen = await show(<FoodOutletScreen />);
    // 411038 is the PIN code of the restaurant itself. That does not mean that it delivers there.
    await waitFor(() => expect(words(screen, "outlet-delivery")).toBe("Does not deliver to 411038"));
    await fireEvent.press(screen.getByTestId("change-pin"));
    await fireEvent.changeText(screen.getByTestId("pin-input"), "560001");
    await fireEvent.press(screen.getByTestId("pin-save"));
    await waitFor(() => expect(words(screen, "outlet-delivery")).toBe("Delivers to 560001"));
    expect(server.to(`${path(RESTAURANT)}/serviceability`).map(({ query }) => query)).toEqual(["pin=411038", "pin=560001"]);
    expect(server.to(path(RESTAURANT)).map(({ query }) => query)).toEqual([""]);
  });

  it("claims nothing if delivery cannot be checked", async () => {
    useFoodPinStore.setState({ typedPin: "560001" });
    server.routes[`${path(RESTAURANT)}/serviceability`] = () => ({ status: 429 });
    const screen = await show(<FoodOutletScreen />);
    await screen.findByTestId("retry-serviceability");
    expect(words(screen, "outlet-delivery")).toBe("Delivery to 560001 could not be checked");
    server.routes[`${path(RESTAURANT)}/serviceability`] = () => ({ data: { pin: "560001", takeaway: "closed", delivery: "closed" } });
    await fireEvent.press(screen.getByTestId("retry-serviceability"));
    await waitFor(() => expect(words(screen, "outlet-delivery")).toBe("Delivery closed now"));
    expect(words(screen, "outlet-takeaway")).toBe("Takeaway closed now");
  });

  it("asks for no PIN code if the outlet does not deliver", async () => {
    server.routes[path(RESTAURANT)] = () => ({ data: outletDetails({ takeaway: "not_offered", delivery: "not_offered" }) });
    const screen = await show(<FoodOutletScreen />);
    await screen.findByTestId("outlet-delivery");
    expect([words(screen, "outlet-takeaway"), words(screen, "outlet-delivery")]).toEqual(["Takeaway not available", "Delivery not available"]);
    expect(screen.queryByTestId("change-pin")).toBeNull();
  });
});

describe("Outlet: menu", () => {
  it("shows categories, prices, sizes, pictures and what is sold out", async () => {
    const screen = await show(<FoodOutletScreen />);
    const thali = within(await screen.findByTestId(`dish-${THALI}`));
    for (const text of ["Example Thali", "₹120", "Rice, dal and two vegetables", "Sizes: Regular, Large (sold out)", "With extras to choose"]) expect(thali.getByText(text)).toBeTruthy();
    expect(thali.getByLabelText("Vegetarian, according to the restaurant")).toBeTruthy();
    expect(thali.getByTestId("food-photo").props.source).toEqual({ uri: `http://localhost:5000${picture(RESTAURANT, THALI)}&size=small` });
    const rice = within(screen.getByTestId(`dish-${RICE}`));
    expect(rice.getByText("Sold out")).toBeTruthy();
    expect(rice.getByTestId("food-placeholder")).toBeTruthy();
    expect(screen.getByLabelText("Example Curd Rice, vegetarian according to the restaurant, ₹90, sold out, view details")).toBeTruthy();
    expect(screen.getByText(/Dharma does not certify them/)).toBeTruthy();
    await fireEvent.press(screen.getByTestId(`dish-${RICE}`));
    expect(mockRouter.push).toHaveBeenCalledWith({ pathname: "/(protected)/food/[outletId]/items/[itemId]", params: { outletId: RESTAURANT, itemId: RICE } });
  });

  it("marks the category that was chosen", async () => {
    const screen = await show(<FoodOutletScreen />);
    const chip = (name: string) => screen.getByTestId(`menu-chip-cat-${name}`).props.accessibilityState.selected;
    await screen.findByTestId("menu-categories");
    expect([chip("Thalis"), chip("Rice")]).toEqual([true, false]);
    await fireEvent.press(screen.getByTestId("menu-chip-cat-Rice"));
    expect([chip("Thalis"), chip("Rice")]).toEqual([false, true]);
  });

  it("draws the placeholder for a picture that cannot be loaded, and tries again with newer data", async () => {
    jest.useFakeTimers();
    const screen = await show(<FoodOutletScreen />);
    await act(async () => { await jest.advanceTimersByTimeAsync(100); });
    const row = () => within(screen.getByTestId(`dish-${THALI}`));
    await fireEvent(row().getByTestId("food-photo"), "error", { nativeEvent: { error: "503" } });
    expect(row().queryByTestId("food-photo")).toBeNull();
    expect(row().getByTestId("food-placeholder")).toBeTruthy();
    await act(async () => { await jest.advanceTimersByTimeAsync(FOOD_REFRESH_MS + 100); });
    expect(row().getByTestId("food-photo")).toBeTruthy();
  });

  it("keeps the details if only the menu fails", async () => {
    server.routes[`${path(RESTAURANT)}/menu`] = () => ({ status: 400 });
    const screen = await show(<FoodOutletScreen />);
    expect(await screen.findByTestId("menu-error")).toBeTruthy();
    expect(screen.getByLabelText("FSSAI licence: 10012345678901")).toBeTruthy();
    server.routes[`${path(RESTAURANT)}/menu`] = () => ({ data: menuOf(RESTAURANT, []) });
    await fireEvent.press(screen.getByText("Try Again"));
    expect(await screen.findByText("No dishes at the moment")).toBeTruthy();
  });
});

describe("Outlet: changes and failures", () => {
  it("never shows the previous outlet while the next one is loading", async () => {
    let answer!: () => void;
    const wait = new Promise<void>((resolve) => { answer = resolve; });
    server.routes[path(KITCHEN)] = () => ({ data: outletDetails({ id: KITCHEN, name: "Zesty Kitchen" }), wait });
    server.routes[`${path(KITCHEN)}/menu`] = () => ({ data: menuOf(KITCHEN, []), wait });
    const screen = await show(<FoodOutletScreen />);
    await screen.findByText("Example Thali");
    mockParams.current = { outletId: KITCHEN };
    await act(async () => useFoodPinStore.setState({ typedPin: null, restored: true }));
    const { QueryClientProvider } = jest.requireActual("@tanstack/react-query");
    const { currentQueries } = jest.requireActual("./foodKit");
    await screen.rerender(<QueryClientProvider client={currentQueries()}><FoodOutletScreen /></QueryClientProvider>);
    expect(screen.getByTestId("outlet-loading")).toBeTruthy();
    expect(screen.queryByText(/Example/)).toBeNull();
    await act(async () => { answer(); await wait; });
    expect((await screen.findAllByText("Zesty Kitchen")).length).toBeGreaterThan(0);
  });

  it("says that an outlet has disappeared, also if it was shown a minute ago", async () => {
    jest.useFakeTimers();
    const screen = await show(<FoodOutletScreen />);
    await act(async () => { await jest.advanceTimersByTimeAsync(100); });
    expect(screen.getByText("Example Thali")).toBeTruthy();
    server.routes[path(RESTAURANT)] = server.routes[`${path(RESTAURANT)}/menu`] = () => ({ status: 404, data: { code: "outlet_not_found" } });
    await act(async () => { await jest.advanceTimersByTimeAsync(FOOD_REFRESH_MS + 100); });
    expect(screen.getByTestId("outlet-missing")).toBeTruthy();
    expect(screen.queryByText("Example Thali")).toBeNull();
    await fireEvent.press(screen.getByText("Back to the List"));
    expect(mockRouter.dismissTo).toHaveBeenCalledWith("/(protected)/food");
  });

  it("offers to try again without a connection, and goes back", async () => {
    server.routes[path(RESTAURANT)] = server.routes[`${path(RESTAURANT)}/menu`] = () => "offline";
    const screen = await show(<FoodOutletScreen />);
    expect(await screen.findByText("Please check your connection.", {}, { timeout: 3000 })).toBeTruthy();
    await fireEvent.press(screen.getByLabelText("Go back"));
    expect(mockRouter.back).toHaveBeenCalled();
    mockRouter.canGoBack.mockReturnValueOnce(false);
    await fireEvent.press(screen.getByLabelText("Go back"));
    expect(mockRouter.replace).toHaveBeenCalledWith("/(protected)/food");
  });
});
