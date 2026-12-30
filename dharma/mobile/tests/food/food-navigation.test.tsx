import { readdirSync, readFileSync, statSync } from "fs";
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
import AddressCreateScreen from "../../app/(protected)/address-create";
import OrdersScreen from "../../app/(protected)/orders/index";
import HomeScreen from "../../app/(protected)/home";
import ProtectedLayout from "../../app/(protected)/_layout";
import { useAuthStore } from "../../src/auth/store";
import { useFoodAddressStore } from "../../src/features/food/order/foodAddress";
import { useFoodPinStore } from "../../src/features/food/pinStore";
import { dish, dishDetails, FakeServer, foodCart, foodOrder, foodQuote, fullAddress, menuOf, ORDER, orderSummary, outletCard, outletDetails, RESTAURANT, startSession, THALI } from "./foodKit";
import { mockDevice } from "./mocks";

jest.mock("expo-crypto", () => jest.requireActual("./mocks").cryptoModule);
jest.mock("expo-secure-store", () => jest.requireActual("./mocks").secureStoreModule);
jest.mock("../../src/features/samagri/productImages", () => ({ getLocalProductImage: () => undefined }));

let server: FakeServer;
let pathname: () => string;
const Login = () => null;
const start = async () => {
  const app = renderRouter({ _layout: RootLayout, "(public)/login": Login, "(protected)/_layout": ProtectedLayout, "(protected)/home": HomeScreen, "(protected)/categories": CategoriesScreen, "(protected)/orders/index": OrdersScreen, "(protected)/address-create": AddressCreateScreen, "(protected)/profile": Login, "(protected)/food/index": FoodHomeScreen, "(protected)/food/cart": FoodCartScreen, "(protected)/food/[outletId]/index": FoodOutletScreen, "(protected)/food/[outletId]/items/[itemId]": FoodDishScreen,
    "(protected)/food/checkout": FoodCheckoutScreen, "(protected)/food/orders/index": FoodOrdersScreen, "(protected)/food/orders/[orderId]/index": FoodOrderScreen, "(protected)/food/orders/[orderId]/payment": FoodPaymentScreen, "(protected)/food/orders/[orderId]/confirmation": FoodConfirmationScreen }, { initialUrl: "/home" });
  pathname = app.getPathname;
  await app;
};
const at = (path: string) => waitFor(() => expect(pathname()).toBe(path));

beforeEach(() => {
  process.env.EXPO_PUBLIC_FOOD_MARKETPLACE_ENABLED = "true";
  mockDevice.clear();
  server = new FakeServer();
  server.routes["/product-categories"] = () => ({ data: [] });
  server.routes["/products"] = () => ({ data: { items: [], page: 1, pageSize: 50, totalCount: 0 } });
  server.routes["/food/outlets"] = () => ({ data: { items: [outletCard()], page: 1, pageSize: 20, totalCount: 1 } });
  server.routes[`/food/outlets/${RESTAURANT}`] = () => ({ data: outletDetails() });
  server.routes[`/food/outlets/${RESTAURANT}/menu`] = () => ({ data: menuOf(RESTAURANT, [["Thalis", [dish()]]]) });
  server.routes[`/food/outlets/${RESTAURANT}/menu/items/${THALI}`] = () => ({ data: dishDetails() });
  startSession();
});

// With the real router, layouts and screens.
describe("From Home to food and back", () => {
  it("starts with Pooja Samagri, opens food without a new tab, and returns by the switch, the tab and the back button", async () => {
    await start();
    expect(screen.getByTestId("switch-samagri").props.accessibilityState.selected).toBe(true);
    expect(server.requests.some(({ path }) => path.startsWith("/food"))).toBe(false);

    await fireEvent.press(screen.getByTestId("switch-food"));
    await at("/food");
    expect(await screen.findByText("Example Restaurant")).toBeTruthy();
    expect(screen.getAllByTestId(/^tab-/).map((tab) => tab.props.testID)).toEqual(["tab-home", "tab-categories", "tab-cart", "tab-orders", "tab-profile"]);
    await fireEvent.press(screen.getByTestId("switch-samagri"));
    await at("/home");

    await fireEvent.press(screen.getByTestId("switch-food"));
    await at("/food");
    await fireEvent.press(screen.getByTestId("tab-home"));
    await at("/home");
    // Nothing of food is left on the stack.
    expect(router.canGoBack()).toBe(false);

    await fireEvent.press(screen.getByTestId("switch-food"));
    await at("/food");
    await act(async () => router.back());
    await at("/home");
  });

  it("goes to an outlet and a dish and step by step back, and another tab returns to food", async () => {
    await start();
    await fireEvent.press(screen.getByTestId("switch-food"));
    await fireEvent.press(await screen.findByTestId(`outlet-${RESTAURANT}`));
    await at(`/food/${RESTAURANT}`);
    await fireEvent.press(await screen.findByTestId(`dish-${THALI}`));
    await at(`/food/${RESTAURANT}/items/${THALI}`);
    await screen.findByTestId("add-button");
    await act(async () => router.back());
    await at(`/food/${RESTAURANT}`);
    await act(async () => router.back());
    await at("/food");
    await fireEvent.press(screen.getByTestId("tab-categories"));
    await at("/categories");
    await act(async () => router.back());
    await at("/food");
  });

  it("adds a dish, opens the food cart and returns to the dish, while the tab Cart stays that of Pooja Samagri", async () => {
    server.routes["/cart"] = () => ({ data: { id: "c", currency: "INR", items: [], total: 0, itemCount: 4 } });
    // One query client serves all tests of this file, so this cart gets a name of its own.
    const cart = foodCart(undefined, { outlet: { id: RESTAURANT, name: "Cart Kitchen", isListed: true, takeaway: "available", delivery: "pin_required" } });
    server.routes["POST /food/cart/items"] = () => ({ data: cart });
    server.routes["/food/cart"] = () => ({ data: server.requests.some(({ method }) => method === "POST") ? cart : foodCart([]) });
    await start();
    await fireEvent.press(screen.getByTestId("switch-food"));
    await fireEvent.press(await screen.findByTestId(`outlet-${RESTAURANT}`));
    await fireEvent.press(await screen.findByTestId(`dish-${THALI}`));
    await fireEvent.press(await screen.findByTestId("add-button"));
    await fireEvent.press(await screen.findByTestId("food-cart-bar"));
    await at("/food/cart");
    expect(await screen.findByTestId("food-cart")).toBeTruthy();
    await act(async () => router.back());
    await at(`/food/${RESTAURANT}/items/${THALI}`);
    await act(async () => router.back());
    await act(async () => router.back());
    await at("/food");
    expect(screen.getAllByTestId(/^tab-/)).toHaveLength(5);
    expect(screen.getByLabelText(/Cart.*4/)).toBeTruthy();
    expect(server.requests.filter(({ method }) => method !== "GET").map(({ path }) => path)).toEqual(["/food/cart/items"]);
  });

  it("orders from the cart to the confirmation, with a new address on the way, and nothing leads back to the checkout", async () => {
    const saved: object[] = [];
    const cart = () => foodCart(server.to("/food/orders").some(({ method }) => method === "POST") ? [] : undefined);
    server.routes["/food/cart"] = () => ({ data: cart() });
    server.routes["/addresses"] = () => ({ data: saved });
    server.routes["POST /addresses"] = () => {
      saved.push(fullAddress({ id: "new" }));
      return { status: 201, data: saved[0] };
    };
    server.routes["/food/checkout/quote"] = () => ({ data: foodQuote() });
    server.routes["POST /food/orders"] = () => ({ status: 201, data: foodOrder() });
    server.routes["/food/orders"] = () => ({ data: { items: [orderSummary()], page: 1, pageSize: 20, totalCount: 1 } });
    server.routes[`/food/orders/${ORDER}`] = () => ({ data: foodOrder() });
    await start();
    await act(async () => router.navigate("/(protected)/food"));
    await act(async () => router.push("/(protected)/food/cart"));
    await fireEvent.press(await screen.findByTestId("food-to-checkout"));
    await at("/food/checkout");
    await fireEvent.press(await screen.findByTestId("food-add-address"));
    await at("/address-create");
    const values = { label: "Home", "contact-name": "Test Customer", "contact-phone": "+919100000099", "line-1": "2 Test Lane", city: "Pune", state: "Maharashtra", "postal-code": "411038" };
    for (const [field, value] of Object.entries(values)) await fireEvent.changeText(screen.getByTestId(`address-${field}`), value);
    await fireEvent.press(screen.getByTestId("save-address"));
    await at("/food/checkout");
    await waitFor(() => expect(screen.getByTestId("place-food-order").props.accessibilityState.disabled).toBe(false));
    expect(server.last("/food/checkout/quote")?.body).toEqual({ fulfilment: "delivery", addressId: "new" });
    await fireEvent.press(screen.getByTestId("place-food-order"));
    await fireEvent.press(await screen.findByTestId("cash-yes"));
    await at(`/food/orders/${ORDER}/confirmation`);
    expect(await screen.findByText("Order received")).toBeTruthy();
    await act(async () => router.back());
    await at("/food/cart");
    expect(await screen.findByTestId("food-cart-empty")).toBeTruthy();
    // The address of food belongs to the customer who chose it.
    expect(useFoodAddressStore.getState().addressId).toBe("new");
    await act(async () => useAuthStore.setState({ status: "unauthenticated", user: null }));
    await at("/login");
    expect(useFoodAddressStore.getState().addressId).toBeNull();
  });

  it("forgets PIN code, food data and food cart when the customer logs out", async () => {
    server.routes["/food/cart"] = () => ({ data: foodCart(undefined, { outlet: { id: RESTAURANT, name: "Cart Kitchen", isListed: true, takeaway: "available", delivery: "pin_required" } }) });
    await start();
    await fireEvent.press(screen.getByTestId("switch-food"));
    await screen.findByText("Example Restaurant");
    await screen.findByTestId("food-cart-bar");
    await act(async () => useFoodPinStore.getState().choose("560001"));
    await waitFor(() => expect(mockDevice.get("dharma.food-pin")).toBe("560001"));
    await waitFor(() => expect(server.last("/food/outlets")?.query).toContain("pin=560001"));
    await act(async () => useAuthStore.setState({ status: "unauthenticated", user: null }));
    await at("/login");
    expect(mockDevice.has("dharma.food-pin")).toBe(false);
    expect(useFoodPinStore.getState().typedPin).toBeNull();
    // The next customer does not see the cart, not even while the answer is on its way.
    expect(screen.queryByTestId("food-cart-bar")).toBeNull();
    const send = server.hold("/food/cart");
    await act(async () => useAuthStore.setState({ status: "authenticated", user: { id: "u2", scope: "CUSTOMER", sessionId: "s2" } }));
    await act(async () => router.replace("/(protected)/food"));
    await at("/food");
    expect(screen.queryByTestId("food-cart-bar")).toBeNull();
    await send();
  });
});

describe("Limits of the food part", () => {
  const root = join(__dirname, "../..");
  const files = (directory: string): string[] => readdirSync(directory).flatMap((name) => (statSync(join(directory, name)).isDirectory() ? files(join(directory, name)) : [join(directory, name)]));
  const sources = [...files(join(root, "src/features/food")), ...files(join(root, "app/(protected)/food")), join(root, "src/api/food.ts"), join(root, "src/api/foodCart.ts"), join(root, "src/api/foodOrders.ts")].map((file) => ({ file, text: readFileSync(file, "utf8") }));

  // Only two files can write: to the food cart, and since phase 4E to the checkout, orders and payments of food.
  it("writes only through two files, writes no logs and knows no Pooja cart, checkout, order or position", () => {
    expect(sources.length).toBeGreaterThan(12);
    for (const { file, text } of sources) {
      if (!/food(Cart|Orders)\.ts$/.test(file)) expect([file, text.match(/api\.(post|put|patch|delete)\b/g)]).toEqual([file, null]);
      if (file.endsWith("foodOrders.ts")) expect(text.match(/["'`]\/food\/[a-z/]*/g)).toEqual(['"/food/orders', '"/food/checkout/quote', "`/food/checkout/quotes/"]);
      // An order keeps its own copy of the phone number, and one file shows it.
      if (file.endsWith("OrderDetails.tsx")) expect(text).toContain("contactPhone: contact.phone");
      else expect([file, text.match(/contactPhone/)]).toEqual([file, null]);
      expect([file, text.match(/console\.|["'`]\/(cart|orders)\b|\["cart"\]|api\/(cart|orders)\b|features\/cart|checkout(Store|Attempt)|latitude|longitude|expo-location/g)]).toEqual([file, null]);
    }
  });
});
