import React from "react";
import { fireEvent, render, waitFor, within } from "@testing-library/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";

import SamagriScreen from "../../app/(protected)/samagri";
import { useAuthStore } from "../../src/auth/store";
import { useCheckoutStore } from "../../src/features/orders/checkoutStore";
import { getLocalProductImage } from "../../src/features/samagri/productImages";

let mockParams: { categoryId?: string; search?: string } = {};
const mockRouter = { back: jest.fn(), push: jest.fn() };
jest.mock("expo-router", () => ({
  useLocalSearchParams: () => mockParams,
  router: { back: () => mockRouter.back(), push: (...args: unknown[]) => mockRouter.push(...args) },
}));

jest.mock("react-native-safe-area-context", () => ({
  SafeAreaView: ({ children }: { children: React.ReactNode }) => children,
  useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 0, left: 0 }),
}));

const mockStorage = new Map<string, string>();
jest.mock("expo-secure-store", () => ({
  isAvailableAsync: async () => true,
  getItemAsync: async (key: string) => mockStorage.get(key) ?? null,
  setItemAsync: async (key: string, value: string) => void mockStorage.set(key, value),
  deleteItemAsync: async (key: string) => void mockStorage.delete(key),
}));

const mockApi = { getProducts: jest.fn(), getCart: jest.fn(), addCartItem: jest.fn() };
jest.mock("../../src/api/catalog", () => ({
  getCategories: async () => [
    { id: "kits", name: "Kits", sortOrder: 1 },
    { id: "diyas", name: "Diyas", sortOrder: 2 },
    { id: "flowers", name: "Flowers", sortOrder: 3 },
    { id: "incense", name: "Incense", sortOrder: 4 },
    { id: "more", name: "More", sortOrder: 5 },
  ],
  getProducts: (...args: unknown[]) => mockApi.getProducts(...args),
}));
jest.mock("../../src/api/cart", () => ({ getCart: () => mockApi.getCart(), addCartItem: (...args: unknown[]) => mockApi.addCartItem(...args) }));

const product = (id: string, name: string, extra = {}) => ({
  id, name, shortDescription: "Everything you need for your new home ceremony.", price: 699, currency: "INR", imageUrl: "https://example.com/kit.jpg",
  category: { id: "kits", name: "Kits", sortOrder: 1 }, isAvailable: true, shopName: "Dharma Store", ...extra,
});
const page = (items: object[], number = 1, totalCount = items.length) => ({ items, page: number, pageSize: 20, totalCount });
const cart = (itemCount: number) => ({ id: "cart-1", currency: "INR", items: itemCount ? [{ id: "line-1", productId: "kit-1", quantity: itemCount }] : [], subtotal: 0, deliveryCharge: 0, serviceCharge: 0, total: 699 * itemCount, itemCount });
const lastRequest = () => mockApi.getProducts.mock.calls.at(-1)[0];

let queryClient: QueryClient;
const show = () => {
  queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(<QueryClientProvider client={queryClient}><SamagriScreen /></QueryClientProvider>);
};

beforeEach(() => {
  jest.resetAllMocks();
  mockStorage.clear();
  mockParams = {};
  useCheckoutStore.setState(useCheckoutStore.getInitialState(), true);
  useAuthStore.setState({ status: "authenticated", user: { id: "customer-1", scope: "CUSTOMER", sessionId: "s" } });
  mockApi.getProducts.mockResolvedValue(page([product("kit-1", "Griha Pravesh Kit")]));
  mockApi.getCart.mockResolvedValue(cart(0));
});
afterEach(() => queryClient?.clear());

describe("Pooja Samagri screen", () => {
  it("resolves seeded catalog image references to bundled artwork", () => {
    expect(getLocalProductImage("catalog/griha-pravesh-kit.png")).toBeTruthy();
    expect(getLocalProductImage("catalog/sandalwood-incense.png")).toBeTruthy();
    expect(getLocalProductImage("catalog/unknown.png")).toBeUndefined();
  });

  it("keeps the catalog structure and local cart visible", async () => {
    const screen = await show();

    expect(screen.getByText("Pooja Samagri")).toBeTruthy();
    expect(screen.getByPlaceholderText("Search pooja samagri")).toBeTruthy();
    expect(await screen.findByText("Kits")).toBeTruthy();
    expect(screen.getByText("Diyas")).toBeTruthy();
    expect(screen.getByText("Flowers")).toBeTruthy();
    expect(screen.getByText("Incense")).toBeTruthy();
    expect(screen.getByText("More")).toBeTruthy();
    expect(screen.getByText("All Products")).toBeTruthy();

    expect(await screen.findByText("Griha Pravesh Kit")).toBeTruthy();
    expect(screen.getByText("1 product")).toBeTruthy();
    expect(screen.getByText("₹699")).toBeTruthy();

    expect(screen.getByLabelText("Add Griha Pravesh Kit to cart")).toBeTruthy();
    expect(screen.getByLabelText("Cart, 0 items")).toBeTruthy();
  });

  it("claims nothing that the catalogue does not know", async () => {
    mockApi.getProducts.mockResolvedValue(page([product("kit-1", "Griha Pravesh Kit", { shortDescription: null }), product("kit-2", "Puja Thali")]));
    const screen = await show();
    await screen.findByText("Griha Pravesh Kit");
    for (const text of [/best ?seller/i, /popular/i, /in stock/i, /% off/i, "♡", "Pooja essentials for your sacred rituals."]) expect(screen.queryByText(text)).toBeNull();
    expect(screen.queryByLabelText(/favou?rite|wishlist/i)).toBeNull();
  });

  it("says that a product is out of stock only if the API does, and then does not sell it", async () => {
    mockApi.getProducts.mockResolvedValue(page([product("kit-1", "Griha Pravesh Kit", { isAvailable: false }), product("kit-2", "Puja Thali")]));
    const screen = await show();
    expect(within(await screen.findByTestId("product-kit-1")).getByText("Out of stock")).toBeTruthy();
    expect(screen.queryByLabelText("Add Griha Pravesh Kit to cart")).toBeNull();
    expect(within(screen.getByTestId("product-kit-2")).queryByText("Out of stock")).toBeNull();
    expect(screen.getByLabelText("Add Puja Thali to cart")).toBeTruthy();
  });

  it("View All leaves the category and the search and shows the complete list", async () => {
    mockParams = { categoryId: "kits", search: "griha" };
    const screen = await show();
    expect(await screen.findByText("Search Results")).toBeTruthy();
    expect(lastRequest()).toMatchObject({ categoryId: "kits", search: "griha", page: 1 });
    await waitFor(() => expect(screen.getByLabelText("Kits category").props.accessibilityState).toEqual({ selected: true }));

    await fireEvent.press(screen.getByLabelText("View all products"));
    expect(screen.getByText("All Products")).toBeTruthy();
    await waitFor(() => expect(lastRequest()).toEqual({ categoryId: undefined, search: undefined, page: 1 }));
    expect(screen.getByPlaceholderText("Search pooja samagri").props.value).toBe("");
    expect(screen.getByLabelText("Kits category").props.accessibilityState).toEqual({ selected: false });
    // The complete list is open now; a button that does nothing would be left.
    expect(screen.queryByLabelText("View all products")).toBeNull();
  });

  it("asks the server once when the customer has stopped typing, and at once when the search is cleared", async () => {
    const screen = await show();
    await screen.findByText("Griha Pravesh Kit");
    const input = screen.getByPlaceholderText("Search pooja samagri");
    for (const text of ["i", "in", "inc", "ince"]) await fireEvent.changeText(input, text);
    expect(mockApi.getProducts).toHaveBeenCalledTimes(1);
    await waitFor(() => expect(lastRequest()).toMatchObject({ search: "ince", page: 1 }));
    expect(mockApi.getProducts).toHaveBeenCalledTimes(2);
    await fireEvent.press(screen.getByLabelText("Clear search"));
    expect(await screen.findByText("All Products")).toBeTruthy();
    expect(lastRequest().search).toBeUndefined();
  });

  it("All leaves the category but keeps the search", async () => {
    mockParams = { categoryId: "kits", search: "griha" };
    const screen = await show();
    await fireEvent.press(await screen.findByLabelText("All categories"));
    await waitFor(() => expect(lastRequest()).toMatchObject({ categoryId: undefined, search: "griha" }));
    expect(screen.getByLabelText("All categories").props.accessibilityState).toEqual({ selected: true });
  });

  it("loads the pages one after another until the list is complete", async () => {
    const all = Array.from({ length: 45 }, (_, index) => product(`p${index}`, `Product ${index}`));
    mockApi.getProducts.mockImplementation(async ({ page: number }) => page(all.slice((number - 1) * 20, number * 20), number, 45));
    const screen = await show();
    expect(await screen.findByText("45 products")).toBeTruthy();
    const list = () => screen.getByTestId("product-list");
    await fireEvent(list(), "endReached");
    await waitFor(() => expect(list().props.data).toHaveLength(40));
    await fireEvent(list(), "endReached");
    await waitFor(() => expect(list().props.data).toHaveLength(45));
    await fireEvent(list(), "endReached");
    expect(mockApi.getProducts.mock.calls.map(([request]) => request.page)).toEqual([1, 2, 3]);
  });

  it("keeps what is loaded if the next page fails, does not repeat it by itself, and offers another try", async () => {
    const first = Array.from({ length: 20 }, (_, index) => product(`p${index}`, `Product ${index}`));
    // The catalogue changed in between: p19 comes again and must not be listed twice.
    mockApi.getProducts.mockResolvedValueOnce(page(first, 1, 21)).mockRejectedValueOnce(new Error("offline")).mockResolvedValueOnce(page([first[19], product("p20", "Product 20")], 2, 21));
    const screen = await show();
    await screen.findByText("21 products");
    const list = () => screen.getByTestId("product-list");
    await fireEvent(list(), "endReached");
    await waitFor(() => expect(list().props.ListFooterComponent).toBeTruthy());
    const again = await screen.findByLabelText("Load more products again");
    await fireEvent(list(), "endReached");
    expect(mockApi.getProducts).toHaveBeenCalledTimes(2);
    await fireEvent.press(again);
    await waitFor(() => expect(list().props.data).toHaveLength(21));
  });

  it("offers another try if the list cannot be loaded", async () => {
    mockApi.getProducts.mockRejectedValueOnce(new Error("offline"));
    const screen = await show();
    await screen.findByTestId("products-error");
    await fireEvent.press(screen.getByLabelText("Try Again"));
    expect(await screen.findByText("Griha Pravesh Kit")).toBeTruthy();
  });

  it("adds to the cart, shows the total of the server and leads to the cart and back", async () => {
    mockApi.addCartItem.mockResolvedValue(cart(1));
    const screen = await show();
    const add = await screen.findByLabelText("Add Griha Pravesh Kit to cart");
    await waitFor(() => expect(add.props.accessibilityState.disabled).toBe(false));
    await fireEvent.press(add);
    expect(mockApi.addCartItem).toHaveBeenCalledWith("kit-1", 1);
    expect(await screen.findByText(/1 Item\s+•\s+₹699/)).toBeTruthy();
    await fireEvent.press(screen.getByLabelText("View cart"));
    expect(mockRouter.push).toHaveBeenLastCalledWith("/(protected)/cart");
    await fireEvent.press(screen.getByLabelText("Go back"));
    expect(mockRouter.back).toHaveBeenCalledTimes(1);
  });
});
