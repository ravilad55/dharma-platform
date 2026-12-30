import { readFileSync } from "fs";
import { join } from "path";
import { act, fireEvent, screen, waitFor } from "@testing-library/react-native";
import { router } from "expo-router";
import { renderRouter } from "expo-router/testing-library";

import RootLayout from "../../app/_layout";
import CategoriesScreen from "../../app/(protected)/categories";
import FoodCartScreen from "../../app/(protected)/food/cart";
import FoodCheckoutScreen from "../../app/(protected)/food/checkout";
import FoodConfirmationScreen from "../../app/(protected)/food/orders/[orderId]/confirmation";
import FoodOrderScreen from "../../app/(protected)/food/orders/[orderId]/index";
import FoodPaymentScreen from "../../app/(protected)/food/orders/[orderId]/payment";
import FoodOrdersScreen from "../../app/(protected)/food/orders/index";
import FoodDishScreen from "../../app/(protected)/food/[outletId]/items/[itemId]";
import FoodOutletScreen from "../../app/(protected)/food/[outletId]/index";
import FoodHomeScreen from "../../app/(protected)/food/index";
import OrdersScreen from "../../app/(protected)/orders/index";
import HomeScreen from "../../app/(protected)/home";
import ProtectedLayout from "../../app/(protected)/_layout";
import { isFoodEnabled } from "../../src/features/food/foodEnabled";
import { dishDetails, endSession, FakeServer, menuOf, outletCard, ORDER, outletDetails, RESTAURANT, startSession, THALI } from "./foodKit";
import { mockDevice } from "./mocks";

jest.mock("expo-secure-store", () => jest.requireActual("./mocks").secureStoreModule);
jest.mock("../../src/features/samagri/productImages", () => ({ getLocalProductImage: () => undefined }));

const NAME = "EXPO_PUBLIC_FOOD_MARKETPLACE_ENABLED";
const before = process.env.EXPO_PUBLIC_FOOD_MARKETPLACE_ENABLED;
const set = (value: string | undefined) => {
  if (value === undefined) delete process.env.EXPO_PUBLIC_FOOD_MARKETPLACE_ENABLED;
  else process.env.EXPO_PUBLIC_FOOD_MARKETPLACE_ENABLED = value;
};
const root = join(__dirname, "../..");
/** The value that a build with this file gets, or undefined. */
const valueIn = (file: string) => readFileSync(join(root, file), "utf8").match(new RegExp(`^${NAME}=(.*)$`, "m"))?.[1].trim();

let server: FakeServer;
let pathname: () => string;
const Empty = () => null;
const start = async (initialUrl = "/home") => {
  const app = renderRouter({ _layout: RootLayout, "(public)/login": Empty, "(protected)/_layout": ProtectedLayout, "(protected)/home": HomeScreen, "(protected)/categories": CategoriesScreen, "(protected)/cart": Empty, "(protected)/orders/index": OrdersScreen, "(protected)/profile": Empty, "(protected)/samagri": Empty, "(protected)/food/index": FoodHomeScreen, "(protected)/food/cart": FoodCartScreen, "(protected)/food/[outletId]/index": FoodOutletScreen, "(protected)/food/[outletId]/items/[itemId]": FoodDishScreen,
    "(protected)/food/checkout": FoodCheckoutScreen, "(protected)/food/orders/index": FoodOrdersScreen, "(protected)/food/orders/[orderId]/index": FoodOrderScreen, "(protected)/food/orders/[orderId]/payment": FoodPaymentScreen, "(protected)/food/orders/[orderId]/confirmation": FoodConfirmationScreen }, { initialUrl });
  pathname = app.getPathname;
  await app;
};
const at = (path: string) => waitFor(() => expect(pathname()).toBe(path));
const foodRequests = () => server.requests.filter(({ path }) => path.startsWith("/food"));

beforeEach(() => {
  mockDevice.clear();
  server = new FakeServer();
  server.routes["/product-categories"] = () => ({ data: [{ id: "c1", name: "Diyas" }] });
  server.routes["/products"] = () => ({ data: { items: [], page: 1, pageSize: 50, totalCount: 0 } });
  server.routes["/food/outlets"] = () => ({ data: { items: [outletCard()], page: 1, pageSize: 20, totalCount: 1 } });
  server.routes[`/food/outlets/${RESTAURANT}`] = () => ({ data: outletDetails() });
  server.routes[`/food/outlets/${RESTAURANT}/menu`] = () => ({ data: menuOf(RESTAURANT, []) });
  server.routes[`/food/outlets/${RESTAURANT}/menu/items/${THALI}`] = () => ({ data: dishDetails() });
  server.routes["/orders"] = () => ({ data: { items: [], page: 1, pageSize: 20, totalCount: 0 } });
  server.routes["/food/orders"] = () => ({ data: { items: [], page: 1, pageSize: 20, totalCount: 0 } });
  startSession();
});
afterEach(() => {
  endSession();
  set(before);
});

describe("FOOD_MARKETPLACE_ENABLED", () => {
  it("is on only for the exact word true", () => {
    set("true");
    expect(isFoodEnabled()).toBe(true);
    for (const value of [undefined, "", "false", "TRUE", "True", " true", "1", "yes", "on", "undefined", "null", "true;"]) {
      set(value);
      expect([value, isFoodEnabled()]).toEqual([value, false]);
    }
  });

  it("is on in Development and Test and off in Production", () => {
    expect([".env.development", ".env.test", ".env.production"].map(valueIn)).toEqual(["true", "true", "false"]);
  });

  it("is read by its full name, because a build replaces only that", () => {
    expect(readFileSync(join(root, "src/features/food/foodEnabled.ts"), "utf8")).toContain(`process.env.${NAME} === "true"`);
  });
});

describe.each([["false", valueIn(".env.production")], ["missing", undefined], ["invalid", "yes"]])("Food switched off: %s", (_name, value) => {
  beforeEach(() => set(value));

  it("shows Pooja Samagri with its five tabs and no way to food", async () => {
    await start();
    expect(await screen.findByText("Diyas")).toBeTruthy();
    expect(screen.queryByTestId("marketplace-switch")).toBeNull();
    expect(screen.queryByText("Food")).toBeNull();
    expect(screen.getByPlaceholderText("Search pooja samagri")).toBeTruthy();
    expect(screen.getAllByTestId(/^tab-/).map((tab) => tab.props.testID)).toEqual(["tab-home", "tab-categories", "tab-cart", "tab-orders", "tab-profile"]);
    for (const tab of ["categories", "cart", "orders", "profile"]) {
      await fireEvent.press(screen.getByTestId(`tab-${tab}`));
      await at(`/${tab}`);
      if (tab === "orders") {
        expect(await screen.findByTestId("orders-empty")).toBeTruthy();
        expect(screen.queryByTestId("orders-switch")).toBeNull();
      }
      await act(async () => router.back());
      await at("/home");
    }
    expect(foodRequests()).toEqual([]);
  });

  it.each(["/food", "/food/cart", `/food/${RESTAURANT}`, `/food/${RESTAURANT}/items/${THALI}`, "/food/checkout", "/food/orders", `/food/orders/${ORDER}`, `/food/orders/${ORDER}/payment`, `/food/orders/${ORDER}/confirmation`])("leads from %s to Home and asks nothing about food", async (url) => {
    await start(url);
    await at("/home");
    expect(await screen.findByText("Shop by Category")).toBeTruthy();
    expect(foodRequests()).toEqual([]);
  });
});

describe.each([".env.development", ".env.test"])("Food switched on with %s", (file) => {
  beforeEach(() => set(valueIn(file)));

  it("switches between Pooja Samagri and Food, with the same five tabs", async () => {
    await start();
    await fireEvent.press(screen.getByTestId("switch-food"));
    await at("/food");
    expect(await screen.findByText("Example Restaurant")).toBeTruthy();
    expect(screen.getAllByTestId(/^tab-/)).toHaveLength(5);
    await fireEvent.press(screen.getByTestId("switch-samagri"));
    await at("/home");
  });

  it("switches between the orders of Pooja Samagri and Food in the tab Orders", async () => {
    await start();
    await fireEvent.press(screen.getByTestId("tab-orders"));
    await at("/orders");
    await fireEvent.press(await screen.findByTestId("switch-food"));
    await at("/food/orders");
    expect(await screen.findByTestId("food-orders-empty")).toBeTruthy();
    expect(screen.getAllByTestId(/^tab-/)).toHaveLength(5);
    await fireEvent.press(screen.getByTestId("switch-samagri"));
    await at("/orders");
    await act(async () => router.back());
    await at("/home");
  });

  it("opens an outlet directly by its address", async () => {
    await start(`/food/${RESTAURANT}`);
    await at(`/food/${RESTAURANT}`);
    expect(await screen.findByTestId("toggle-hours")).toBeTruthy();
  });
});
