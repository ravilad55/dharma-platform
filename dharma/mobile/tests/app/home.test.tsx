import React from "react";
import { fireEvent, render, waitFor, within } from "@testing-library/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";

import HomeScreen from "../../app/(protected)/home";
import { useAuthStore } from "../../src/auth/store";
import { useCheckoutStore } from "../../src/features/orders/checkoutStore";
import { useOrderReviewStore } from "../../src/features/orders/orderReviewStore";

let mockRedirectHref: string | null = null;
const mockRouter = { push: jest.fn(), replace: jest.fn(), navigate: jest.fn(), dismissTo: jest.fn(), back: jest.fn() };

jest.mock("expo-router", () => ({
  router: {
    push: (...args: unknown[]) => mockRouter.push(...args),
    replace: (...args: unknown[]) => mockRouter.replace(...args),
    navigate: (...args: unknown[]) => mockRouter.navigate(...args),
    dismissTo: (...args: unknown[]) => mockRouter.dismissTo(...args),
  },
  Redirect: ({ href }: { href: string }) => {
    mockRedirectHref = href;
    return null;
  },
}));
jest.mock("react-native-safe-area-context", () => ({ SafeAreaView: ({ children }: { children: React.ReactNode }) => children }));

// Jest knows .svg files only as assets, not as components.
jest.mock("../../src/features/samagri/productImages", () => ({ getLocalProductImage: () => undefined }));

const mockStorage = new Map<string, string>();
jest.mock("expo-secure-store", () => ({
  isAvailableAsync: async () => true,
  getItemAsync: async (key: string) => mockStorage.get(key) ?? null,
  setItemAsync: async (key: string, value: string) => void mockStorage.set(key, value),
  deleteItemAsync: async (key: string) => void mockStorage.delete(key),
}));

const mockApi = { getCategories: jest.fn(), getProducts: jest.fn(), getCart: jest.fn(), addCartItem: jest.fn(), updateCartItem: jest.fn(), removeCartItem: jest.fn(), getAddresses: jest.fn() };
jest.mock("../../src/api/catalog", () => ({ getCategories: () => mockApi.getCategories(), getProducts: (...args: unknown[]) => mockApi.getProducts(...args) }));
jest.mock("../../src/api/cart", () => ({
  getCart: () => mockApi.getCart(),
  addCartItem: (...args: unknown[]) => mockApi.addCartItem(...args),
  updateCartItem: (...args: unknown[]) => mockApi.updateCartItem(...args),
  removeCartItem: (...args: unknown[]) => mockApi.removeCartItem(...args),
}));
jest.mock("../../src/api/addresses", () => ({ getAddresses: () => mockApi.getAddresses() }));

const kits = { id: "cat-kits", name: "Kits", sortOrder: 1 };
const incense = { id: "cat-incense", name: "Incense", sortOrder: 2 };
const product = (id: string, name: string, category = kits, extra = {}) => ({ id, name, shortDescription: "", price: 399, currency: "INR", imageUrl: null, category, isAvailable: true, shopName: "Shop", ...extra });
const page = (...items: object[]) => ({ items, page: 1, pageSize: 50, totalCount: items.length });
const cart = (quantity: number) => ({
  id: "cart-1", currency: "INR", subtotal: 0, deliveryCharge: 0, serviceCharge: 0, total: 0, itemCount: quantity, hasPriceChanges: false, currentSubtotal: 0, currentTotal: 0,
  items: quantity ? [{ id: "line-1", productId: "kit", name: "Griha Pravesh Kit", quantity, unitPrice: 399, subtotal: 0, available: true }] : [],
});
const address = (id: string, city: string, isDefault: boolean) => ({ id, label: id, city, state: "Maharashtra", isDefault });

let queryClient: QueryClient;
const show = () => {
  queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(<QueryClientProvider client={queryClient}><HomeScreen /></QueryClientProvider>);
};

beforeEach(() => {
  jest.resetAllMocks();
  mockRedirectHref = null;
  mockStorage.clear();
  useCheckoutStore.setState(useCheckoutStore.getInitialState(), true);
  useOrderReviewStore.getState().setSelectedAddressId(null);
  useAuthStore.setState({ status: "authenticated", user: { id: "usr-444", displayName: "Ravi Sharma", scope: "CUSTOMER", sessionId: "sess-888" }, challenge: null, phoneNumber: "+919876543210" });
  mockApi.getCategories.mockResolvedValue([kits, incense]);
  mockApi.getProducts.mockResolvedValue(page(product("kit", "Griha Pravesh Kit"), product("stick", "Sandalwood Sticks", incense)));
  mockApi.getCart.mockResolvedValue(cart(0));
  mockApi.getAddresses.mockResolvedValue([address("home", "Thane", false), address("work", "Pune", true)]);
});
afterEach(() => queryClient?.clear());

describe("Home: header", () => {
  it("shows where the order goes and leads to the addresses", async () => {
    const screen = await show();
    expect(screen.getByText("Deliver to")).toBeTruthy();
    expect(screen.getByLabelText("Dharma")).toBeTruthy();
    expect(await screen.findByText("work · Pune")).toBeTruthy();
    await waitFor(() => expect(screen.getByLabelText(/Tap to change location/)).toBeTruthy());
    await fireEvent.press(screen.getByLabelText(/Tap to change location/));
    expect(mockRouter.push).toHaveBeenCalledWith("/(protected)/address-select?from=home");
  });

  it("asks for an address if there is none", async () => {
    mockApi.getAddresses.mockResolvedValue([]);
    const screen = await show();
    expect(await screen.findByText("Add address")).toBeTruthy();
  });

  it("offers no notifications, because there are none yet", async () => {
    const screen = await show();
    expect(screen.queryByLabelText(/Notifications/)).toBeNull();
  });

  it("does NOT display internal debug details (Account Scope, User ID, Session ID)", async () => {
    const screen = await show();
    for (const text of ["Account Scope", "User ID", "Session ID"]) expect(screen.queryByText(text)).toBeNull();
  });

  it("redirects to login when user is unauthenticated", async () => {
    useAuthStore.setState({ status: "unauthenticated" });
    await show();
    expect(mockRedirectHref).toBe("/(public)/login");
  });
});

describe("Home: finding products", () => {
  const list = (params: object) => ({ pathname: "/(protected)/samagri", params });

  it("searches products, and does nothing for an empty text", async () => {
    const screen = await show();
    const input = screen.getByPlaceholderText("Search pooja samagri");
    await fireEvent.changeText(input, "   ");
    await fireEvent(input, "submitEditing");
    expect(mockRouter.push).not.toHaveBeenCalled();
    await fireEvent.changeText(input, " camphor ");
    await fireEvent(input, "submitEditing");
    expect(mockRouter.push).toHaveBeenCalledWith(list({ search: "camphor" }));
  });

  it("suggests the matching category of the backend", async () => {
    const screen = await show();
    await screen.findByTestId("category-cat-incense");
    await fireEvent.changeText(screen.getByPlaceholderText(/Search pooja samagri/), "inc");
    expect(screen.queryByLabelText("Kits in Categories")).toBeNull();
    await fireEvent.press(screen.getByLabelText("Incense in Categories"));
    expect(mockRouter.push).toHaveBeenCalledWith(list({ categoryId: "cat-incense" }));
  });

  it("opens the list from the banner, a category and View All", async () => {
    const screen = await show();
    await fireEvent.press(await screen.findByTestId("category-cat-kits"));
    expect(mockRouter.push).toHaveBeenLastCalledWith(list({ categoryId: "cat-kits" }));
    await fireEvent.press(screen.getByTestId("promo-banner"));
    expect(mockRouter.push).toHaveBeenLastCalledWith(list({}));
    await fireEvent.press(screen.getByLabelText("View all, Shop by Category"));
    expect(mockRouter.navigate).toHaveBeenLastCalledWith("/(protected)/categories");
  });

  it("shows daily and festival products only if they are not on the page yet", async () => {
    const first = Array.from({ length: 6 }, (_, index) => product(`p${index}`, `Kit ${index}`));
    const stick = product("stick", "Sandalwood Sticks", incense);
    const screen = await show();
    // Both products of the small catalogue are in the first section.
    expect(within(await screen.findByTestId("products-grid")).getByText("Sandalwood Sticks")).toBeTruthy();
    expect(screen.queryByTestId("daily-section")).toBeNull();

    mockApi.getProducts.mockResolvedValue(page(...first, stick, product("set", "Copper Set")));
    await queryClient.refetchQueries({ queryKey: ["products", "overview"] });
    const daily = within(await screen.findByTestId("daily-section"));
    expect(daily.getByText("Sandalwood Sticks")).toBeTruthy();
    expect(daily.queryByText("Copper Set")).toBeNull();
    expect(screen.getAllByText("Sandalwood Sticks")).toHaveLength(1);
    expect(screen.queryByTestId("festival-section")).toBeNull();
    // Nothing in the catalogue supports these.
    for (const text of [/best ?seller/i, /recommended/i, /% off/i]) expect(screen.queryByText(text)).toBeNull();

    mockApi.getProducts.mockResolvedValue(page(...first, product("lamp", "Diwali Lamp Box")));
    await queryClient.refetchQueries({ queryKey: ["products", "overview"] });
    expect(within(await screen.findByTestId("festival-section")).getByText("Diwali Lamp Box")).toBeTruthy();
  });
});

describe("Home: cart", () => {
  const grid = async (screen: Awaited<ReturnType<typeof show>>) => within(await screen.findByTestId("products-grid"));

  it("adds, changes and removes a product through the cart API and shows the server's count", async () => {
    mockApi.addCartItem.mockResolvedValue(cart(1));
    mockApi.updateCartItem.mockResolvedValueOnce(cart(2)).mockResolvedValueOnce(cart(1));
    mockApi.removeCartItem.mockResolvedValue(cart(0));
    const screen = await show();
    const add = (await grid(screen)).getByLabelText("Add Griha Pravesh Kit to cart");
    await waitFor(() => expect(add.props.accessibilityState.disabled).toBe(false));
    await fireEvent.press(add);
    await waitFor(() => expect(screen.getByTestId("tab-cart").props.accessibilityLabel).toBe("Cart, 1 item"));
    expect(mockApi.addCartItem).toHaveBeenCalledWith("kit", 1);

    await fireEvent.press((await grid(screen)).getByLabelText("Add one Griha Pravesh Kit"));
    await waitFor(() => expect(screen.getByTestId("tab-cart").props.accessibilityLabel).toBe("Cart, 2 items"));
    expect(mockApi.updateCartItem).toHaveBeenCalledWith("line-1", 2);

    await fireEvent.press((await grid(screen)).getByLabelText("Remove one Griha Pravesh Kit"));
    await waitFor(() => expect(screen.getByTestId("tab-cart").props.accessibilityLabel).toBe("Cart, 1 item"));
    expect(mockApi.updateCartItem).toHaveBeenLastCalledWith("line-1", 1);
    await fireEvent.press((await grid(screen)).getByLabelText("Remove one Griha Pravesh Kit"));
    await waitFor(() => expect(screen.getByTestId("tab-cart").props.accessibilityLabel).toBe("Cart"));
    expect(mockApi.removeCartItem).toHaveBeenCalledWith("line-1");
  });

  it("explains a refusal", async () => {
    mockApi.addCartItem.mockRejectedValue({ isAxiosError: true, response: { status: 409, data: { code: "cart_shop_conflict" } } });
    const screen = await show();
    const add = (await grid(screen)).getByLabelText("Add Griha Pravesh Kit to cart");
    await waitFor(() => expect(add.props.accessibilityState.disabled).toBe(false));
    await fireEvent.press(add);
    expect(await screen.findByText("Your cart has products from another shop. Please clear your cart first.")).toBeTruthy();
  });

  it("offers no purchase of an unavailable product", async () => {
    mockApi.getProducts.mockResolvedValue(page(product("kit", "Griha Pravesh Kit", kits, { isAvailable: false })));
    const screen = await show();
    expect((await grid(screen)).getByText("Out of stock")).toBeTruthy();
    expect(screen.queryByLabelText("Add Griha Pravesh Kit to cart")).toBeNull();
  });

  it("changes neither cart nor address while an order is open", async () => {
    mockStorage.set("dharma.checkout-attempt.usr-444", JSON.stringify({ customerId: "usr-444", addressId: "work", idempotencyKey: "stored-key", state: "unconfirmed" }));
    const screen = await show();
    expect(await screen.findByTestId("pending-order-notice")).toBeTruthy();
    const add = (await grid(screen)).getByLabelText("Add Griha Pravesh Kit to cart");
    expect(add.props.accessibilityState.disabled).toBe(true);
    await fireEvent.press(add);
    expect(mockApi.addCartItem).not.toHaveBeenCalled();
    await fireEvent.press(await screen.findByLabelText("Current location: work · Pune"));
    expect(mockRouter.push).not.toHaveBeenCalled();
  });
});

describe("Home: states", () => {
  it("shows placeholders while loading", async () => {
    mockApi.getCategories.mockReturnValue(new Promise(() => undefined));
    mockApi.getProducts.mockReturnValue(new Promise(() => undefined));
    const screen = await show();
    expect(screen.getByTestId("categories-loading")).toBeTruthy();
    expect(screen.getByTestId("products-loading")).toBeTruthy();
  });

  it("recovers from an error without hiding what did load", async () => {
    mockApi.getProducts.mockRejectedValueOnce(new Error("offline"));
    const screen = await show();
    expect(await screen.findByTestId("products-error")).toBeTruthy();
    expect(await screen.findByTestId("category-cat-kits")).toBeTruthy();
    await fireEvent.press(within(screen.getByTestId("products-error")).getByLabelText("Try Again"));
    expect(await screen.findByTestId("products-grid")).toBeTruthy();
  });

  it("says when the shop is empty", async () => {
    mockApi.getCategories.mockResolvedValue([]);
    mockApi.getProducts.mockResolvedValue(page());
    const screen = await show();
    expect(await screen.findByTestId("products-empty")).toBeTruthy();
    expect(await screen.findByTestId("categories-empty")).toBeTruthy();
  });
});
