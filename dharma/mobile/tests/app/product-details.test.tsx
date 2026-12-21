import React from "react";
import { act, fireEvent, render, renderHook, waitFor, within } from "@testing-library/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";

import ProductDetailsScreen from "../../app/(protected)/samagri/[productId]";
import CategoriesScreen from "../../app/(protected)/categories";
import HomeScreen from "../../app/(protected)/home";
import SamagriScreen from "../../app/(protected)/samagri";
import { useAuthStore } from "../../src/auth/store";
import { useCartQuantities } from "../../src/features/cart/useCartQuantities";
import { useCheckoutStore } from "../../src/features/orders/checkoutStore";

let mockParams: { productId?: string; categoryId?: string } = {};
let mockRedirectHref: string | null = null;
const mockRouter = { push: jest.fn(), replace: jest.fn(), navigate: jest.fn(), dismissTo: jest.fn(), back: jest.fn(), canGoBack: jest.fn() };
jest.mock("expo-router", () => ({
  useLocalSearchParams: () => mockParams,
  router: {
    push: (...args: unknown[]) => mockRouter.push(...args),
    replace: (...args: unknown[]) => mockRouter.replace(...args),
    navigate: (...args: unknown[]) => mockRouter.navigate(...args),
    dismissTo: (...args: unknown[]) => mockRouter.dismissTo(...args),
    back: () => mockRouter.back(),
    canGoBack: () => mockRouter.canGoBack(),
  },
  Redirect: ({ href }: { href: string }) => {
    mockRedirectHref = href;
    return null;
  },
}));
jest.mock("react-native-safe-area-context", () => ({
  SafeAreaView: ({ children }: { children: React.ReactNode }) => children,
  useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 34, left: 0 }),
}));

// Jest knows .svg files only as assets, not as components.
jest.mock("../../src/features/samagri/productImages", () => ({ getLocalProductImage: () => undefined }));

const mockStorage = new Map<string, string>();
jest.mock("expo-secure-store", () => ({
  isAvailableAsync: async () => true,
  getItemAsync: async (key: string) => mockStorage.get(key) ?? null,
  setItemAsync: async (key: string, value: string) => void mockStorage.set(key, value),
  deleteItemAsync: async (key: string) => void mockStorage.delete(key),
}));

const mockApi = { getProduct: jest.fn(), getProducts: jest.fn(), getCategories: jest.fn(), getCart: jest.fn(), addCartItem: jest.fn(), updateCartItem: jest.fn(), removeCartItem: jest.fn(), getAddresses: jest.fn() };
jest.mock("../../src/api/catalog", () => ({
  getProduct: (...args: unknown[]) => mockApi.getProduct(...args),
  getProducts: (...args: unknown[]) => mockApi.getProducts(...args),
  getCategories: () => mockApi.getCategories(),
}));
jest.mock("../../src/api/cart", () => ({
  getCart: () => mockApi.getCart(),
  addCartItem: (...args: unknown[]) => mockApi.addCartItem(...args),
  updateCartItem: (...args: unknown[]) => mockApi.updateCartItem(...args),
  removeCartItem: (...args: unknown[]) => mockApi.removeCartItem(...args),
}));
jest.mock("../../src/api/addresses", () => ({ getAddresses: () => mockApi.getAddresses() }));

const kits = { id: "cat-kits", name: "Kits", sortOrder: 1 };
const details = (extra = {}) => ({ id: "kit-1", name: "Griha Pravesh Kit", description: "Essential samagri for your new home ceremony.", price: 899, currency: "INR", imageUrl: "https://example.com/kit.jpg", category: kits, isAvailable: true, shopName: "Dharma Store", ...extra });
const summary = (id: string, name: string, extra = {}) => ({ id, name, shortDescription: "", price: 749, currency: "INR", imageUrl: null, category: kits, isAvailable: true, shopName: "Dharma Store", ...extra });
const page = (...items: object[]) => ({ items, page: 1, pageSize: 20, totalCount: items.length });
const line = (quantity: number, extra = {}) => ({ id: "line-1", productId: "kit-1", name: "Griha Pravesh Kit", quantity, unitPrice: 899, subtotal: 899 * quantity, available: true, priceChanged: false, currentUnitPrice: 899, unitPriceDifference: 0, currentSubtotal: 899 * quantity, ...extra });
const cart = (quantity: number, extra = {}) => ({ id: "cart-1", currency: "INR", items: quantity ? [line(quantity, extra)] : [], subtotal: 0, deliveryCharge: 0, serviceCharge: 0, total: 0, itemCount: quantity, hasPriceChanges: false, currentSubtotal: 0, currentTotal: 0 });
const refusal = (status: number, code?: string) => ({ isAxiosError: true, message: "x", response: { status, data: { title: "Generic title", code } } });
const offline = { isAxiosError: true, message: "Network Error" };

let queryClient: QueryClient;
const showScreen = (screen: React.ReactElement) => {
  queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, retryDelay: 1 }, mutations: { retry: false } } });
  return render(<QueryClientProvider client={queryClient}>{screen}</QueryClientProvider>);
};
const show = () => showScreen(<ProductDetailsScreen />);
type Screen = Awaited<ReturnType<typeof show>>;
const addButton = (screen: Screen) => screen.getByTestId("add-to-cart");
const ready = async (screen: Screen) => {
  await screen.findByTestId("product-price");
  await waitFor(() => expect(addButton(screen).props.accessibilityState.disabled).toBe(false));
};

beforeEach(() => {
  jest.resetAllMocks();
  mockStorage.clear();
  mockRedirectHref = null;
  mockParams = { productId: "kit-1" };
  useCheckoutStore.setState(useCheckoutStore.getInitialState(), true);
  useAuthStore.setState({ ...useAuthStore.getInitialState(), status: "authenticated", user: { id: "customer-1", scope: "CUSTOMER", sessionId: "s" } }, true);
  mockApi.getProduct.mockResolvedValue(details());
  mockApi.getProducts.mockResolvedValue(page(summary("kit-1", "Griha Pravesh Kit")));
  mockApi.getCategories.mockResolvedValue([kits]);
  mockApi.getCart.mockResolvedValue(cart(0));
  mockApi.getAddresses.mockResolvedValue([]);
});
afterEach(() => queryClient?.clear());

describe("product details: what is shown", () => {
  it("shows the product that the API returns for the id", async () => {
    let answer: (value: unknown) => void = () => undefined;
    mockApi.getProduct.mockReturnValue(new Promise((resolve) => { answer = resolve; }));
    const screen = await show();
    expect(screen.getByTestId("product-loading")).toBeTruthy();
    await act(async () => answer(details()));
    expect(await screen.findByText("Griha Pravesh Kit")).toBeTruthy();
    expect(mockApi.getProduct).toHaveBeenCalledWith("kit-1");
    expect(screen.queryByTestId("product-loading")).toBeNull();
    expect(screen.getByTestId("product-price")).toHaveTextContent("₹899");
    expect(screen.getByText("Essential samagri for your new home ceremony.")).toBeTruthy();
    expect(screen.getByLabelText("Category: Kits")).toBeTruthy();
    expect(screen.getByLabelText("Sold by: Dharma Store")).toBeTruthy();
  });

  it("claims nothing that the API does not say", async () => {
    const screen = await show();
    await ready(screen);
    for (const text of [/in stock/i, /out of stock/i, /% off/i, /rating|review/i, /best ?seller/i, /deliver(y|ed) (by|in|on)/i, /recommended|you may also like/i, /usage|how to use|ingredients/i]) expect(screen.queryByText(text)).toBeNull();
  });

  it("leaves out the description if there is none", async () => {
    for (const description of [null, undefined, "   "]) {
      mockApi.getProduct.mockResolvedValue(details({ description }));
      const screen = await show();
      await ready(screen);
      expect(screen.queryByTestId("product-description")).toBeNull();
      expect(screen.queryByText("Description")).toBeNull();
      await screen.unmount();
    }
  });

  it("shows no amount and sells nothing without a price or a currency", async () => {
    for (const extra of [{ price: null }, { price: undefined }, { currency: undefined }]) {
      mockApi.getProduct.mockResolvedValue(details(extra));
      const screen = await show();
      expect(await screen.findByText("The price is not available at the moment.")).toBeTruthy();
      expect(screen.queryByText(/₹/)).toBeNull();
      expect(addButton(screen).props.accessibilityState.disabled).toBe(true);
      await fireEvent.press(addButton(screen));
      await screen.unmount();
    }
    expect(mockApi.addCartItem).not.toHaveBeenCalled();
  });

  it("says Out of stock only if the API says that the product is not available, and then does not sell it", async () => {
    mockApi.getProduct.mockResolvedValue(details({ isAvailable: false }));
    const screen = await show();
    expect(await screen.findByTestId("product-unavailable")).toBeTruthy();
    expect(screen.queryByLabelText("Increase quantity")).toBeNull();
    expect(addButton(screen).props.accessibilityState.disabled).toBe(true);
    await fireEvent.press(addButton(screen));
    expect(mockApi.addCartItem).not.toHaveBeenCalled();
  });

  it("lists other products of the category without the product itself, and nothing if there are none", async () => {
    mockApi.getProducts.mockResolvedValue(page(summary("kit-1", "Griha Pravesh Kit"), summary("kit-2", "Satyanarayan Kit")));
    const screen = await show();
    const related = within(await screen.findByTestId("related-products"));
    expect(mockApi.getProducts).toHaveBeenCalledWith({ categoryId: "cat-kits", pageSize: 9 });
    expect(related.getByText("More from Kits")).toBeTruthy();
    expect(related.queryByTestId("product-kit-1")).toBeNull();
    await fireEvent.press(related.getByTestId("open-product-kit-2"));
    expect(mockRouter.push).toHaveBeenLastCalledWith({ pathname: "/(protected)/samagri/[productId]", params: { productId: "kit-2" } });
    await screen.unmount();

    mockApi.getProducts.mockResolvedValue(page(summary("kit-1", "Griha Pravesh Kit")));
    const alone = await show();
    await ready(alone);
    expect(alone.queryByTestId("related-products")).toBeNull();
  });
});

describe("product details: states", () => {
  it("explains a product that does not exist (any more), without asking again", async () => {
    mockApi.getProduct.mockRejectedValue(refusal(404));
    const screen = await show();
    expect(await screen.findByTestId("product-missing")).toBeTruthy();
    expect(mockApi.getProduct).toHaveBeenCalledTimes(1);
    expect(screen.queryByTestId("add-to-cart")).toBeNull();
    await fireEvent.press(screen.getByLabelText("View All Products"));
    expect(mockRouter.replace).toHaveBeenCalledWith({ pathname: "/(protected)/samagri", params: {} });
  });

  it("does not keep showing a product from the cache that is gone in the meantime", async () => {
    const screen = await show();
    await ready(screen);
    mockApi.getProduct.mockRejectedValue(refusal(404));
    await act(async () => void (await queryClient.refetchQueries({ queryKey: ["product", "kit-1"] })));
    expect(await screen.findByTestId("product-missing")).toBeTruthy();
    expect(screen.queryByText("Griha Pravesh Kit")).toBeNull();
  });

  it("keeps the product if only asking again fails", async () => {
    const screen = await show();
    await ready(screen);
    mockApi.getProduct.mockRejectedValue(offline);
    await act(async () => void (await queryClient.refetchQueries({ queryKey: ["product", "kit-1"] })));
    expect(screen.getByText("Griha Pravesh Kit")).toBeTruthy();
  });

  it("offers another try after a failure of the network or the server", async () => {
    mockApi.getProduct.mockRejectedValueOnce(offline).mockRejectedValueOnce(refusal(500));
    const screen = await show();
    expect(await screen.findByTestId("product-error")).toBeTruthy();
    expect(screen.queryByText("Generic title")).toBeNull();
    await fireEvent.press(screen.getByLabelText("Try Again"));
    expect(await screen.findByText("Griha Pravesh Kit")).toBeTruthy();
  });

  it("leads to the login without a session", async () => {
    useAuthStore.setState({ status: "unauthenticated", user: null });
    await show();
    expect(mockRedirectHref).toBe("/(public)/login");
    expect(mockApi.getProduct).not.toHaveBeenCalled();
  });

  it("restores the session first if it is opened directly", async () => {
    const bootstrap = jest.fn(async () => useAuthStore.setState({ status: "authenticated", user: { id: "customer-1", scope: "CUSTOMER", sessionId: "s" } }));
    let finish = () => undefined as void;
    useAuthStore.setState({ status: "bootstrapping", user: null, bootstrap: () => new Promise((resolve) => { finish = () => void bootstrap().then(resolve); }) });
    const screen = await show();
    expect(screen.getByTestId("product-loading")).toBeTruthy();
    // A cart request without a session would start a second, competing refresh.
    expect(mockApi.getCart).not.toHaveBeenCalled();
    await act(async () => finish());
    expect(await screen.findByText("Griha Pravesh Kit")).toBeTruthy();
    expect(mockApi.getCart).toHaveBeenCalled();
  });
});

describe("product details: quantity", () => {
  it("goes up and down in whole units, never below one, and has no upper limit of its own", async () => {
    const screen = await show();
    await ready(screen);
    const quantity = () => screen.getByTestId("quantity").props.accessibilityLabel;
    const less = () => screen.getByLabelText("Decrease quantity");
    expect(quantity()).toBe("Quantity 1");
    expect(less().props.accessibilityState.disabled).toBe(true);
    await fireEvent.press(less());
    expect(quantity()).toBe("Quantity 1");
    for (let i = 0; i < 24; i++) await fireEvent.press(screen.getByLabelText("Increase quantity"));
    expect(quantity()).toBe("Quantity 25");
    await fireEvent.press(less());
    expect(quantity()).toBe("Quantity 24");
    expect(screen.getByText("Price for 24")).toBeTruthy();
    expect(screen.getByTestId("bar-price")).toHaveTextContent("₹21,576");
  });

  it("has no rounding error in the price for several units", async () => {
    mockApi.getProduct.mockResolvedValue(details({ price: 19.99 }));
    const screen = await show();
    await ready(screen);
    for (let i = 0; i < 2; i++) await fireEvent.press(screen.getByLabelText("Increase quantity"));
    expect(screen.getByTestId("bar-price")).toHaveTextContent("₹59.97");
  });
});

describe("product details: cart", () => {
  it("adds the chosen quantity to what is in the cart, confirms it and updates the badge", async () => {
    mockApi.getCart.mockResolvedValue(cart(2));
    mockApi.addCartItem.mockResolvedValue(cart(5));
    const screen = await show();
    await ready(screen);
    expect(await screen.findByText("2 in your cart")).toBeTruthy();
    expect(screen.getByLabelText("Cart, 2 items")).toBeTruthy();
    for (let i = 0; i < 2; i++) await fireEvent.press(screen.getByLabelText("Increase quantity"));
    await fireEvent.press(addButton(screen));
    expect(await screen.findByText("Added 3 to your cart.")).toBeTruthy();
    expect(mockApi.addCartItem.mock.calls).toEqual([["kit-1", 3]]);
    expect(mockApi.updateCartItem).not.toHaveBeenCalled();
    expect(screen.getByLabelText("Cart, 5 items")).toBeTruthy();
    expect(screen.getByText("5 in your cart")).toBeTruthy();
    expect(screen.getByTestId("quantity").props.accessibilityLabel).toBe("Quantity 1");
    await fireEvent.press(screen.getByLabelText("View cart"));
    expect(mockRouter.push).toHaveBeenLastCalledWith("/(protected)/cart");
  });

  it("sends one request for quick taps and shows that it is busy", async () => {
    let answer: (value: unknown) => void = () => undefined;
    mockApi.addCartItem.mockReturnValue(new Promise((resolve) => { answer = resolve; }));
    const screen = await show();
    await ready(screen);
    await fireEvent.press(addButton(screen));
    await waitFor(() => expect(addButton(screen).props.accessibilityState).toEqual({ disabled: true, busy: true }));
    await fireEvent.press(addButton(screen));
    expect(mockApi.addCartItem).toHaveBeenCalledTimes(1);
    expect(screen.getByLabelText("Increase quantity").props.accessibilityState.disabled).toBe(true);
    await act(async () => answer(cart(1)));
    expect(await screen.findByTestId("add-success")).toBeTruthy();

    // Afterwards it works again.
    mockApi.addCartItem.mockResolvedValue(cart(2));
    await fireEvent.press(addButton(screen));
    await waitFor(() => expect(mockApi.addCartItem).toHaveBeenCalledTimes(2));
  });

  it("sends one request even if the second tap comes before the button is drawn again", async () => {
    mockApi.addCartItem.mockResolvedValue(cart(1));
    queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const wrapper = ({ children }: { children: React.ReactNode }) => <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
    const { result } = await renderHook(() => useCartQuantities(), { wrapper });
    await waitFor(() => expect(result.current.disabled).toBe(false));
    await act(async () => {
      const { addToCart, changeQuantity } = result.current;
      addToCart("kit-1", 1);
      addToCart("kit-1", 1);
      changeQuantity("kit-1", 1);
    });
    await waitFor(() => expect(result.current.quantityOf("kit-1")).toBe(1));
    expect(mockApi.addCartItem).toHaveBeenCalledTimes(1);
  });

  it.each([
    [409, "cart_shop_conflict", "Your cart has products from another shop. Please clear your cart first."],
    [409, "cart_concurrent", "Your cart is being updated. Please try again in a moment."],
    [422, "invalid_quantity", "This quantity is not possible."],
  ])("explains a refusal: %s %s", async (status, code, message) => {
    mockApi.addCartItem.mockRejectedValue(refusal(status, code));
    const screen = await show();
    await ready(screen);
    await fireEvent.press(screen.getByLabelText("Increase quantity"));
    await fireEvent.press(addButton(screen));
    expect(await screen.findByText(message)).toBeTruthy();
    expect(screen.queryByTestId("add-success")).toBeNull();
    // The choice stays for another try.
    expect(screen.getByTestId("quantity").props.accessibilityLabel).toBe("Quantity 2");
    await waitFor(() => expect(addButton(screen).props.accessibilityState.disabled).toBe(false));
  });

  it("notices that the product became unavailable", async () => {
    const screen = await show();
    await ready(screen);
    mockApi.addCartItem.mockRejectedValue(refusal(422, "product_unavailable"));
    mockApi.getProduct.mockRejectedValue(refusal(404));
    await fireEvent.press(addButton(screen));
    expect(await screen.findByTestId("product-missing")).toBeTruthy();
  });

  it("shows the real cart if the answer got lost, so that nobody adds twice by mistake", async () => {
    const screen = await show();
    await ready(screen);
    mockApi.addCartItem.mockRejectedValue(offline);
    mockApi.getCart.mockResolvedValue(cart(1));
    await fireEvent.press(addButton(screen));
    expect(await screen.findByText("Unable to connect to Dharma server. Please check your network connection.")).toBeTruthy();
    expect(await screen.findByText("1 in your cart")).toBeTruthy();
    expect(mockApi.addCartItem).toHaveBeenCalledTimes(1);
  });

  it("says that the price changed while the screen was open, and shows the new one", async () => {
    const screen = await show();
    await ready(screen);
    mockApi.addCartItem.mockResolvedValue(cart(1, { unitPrice: 949, currentUnitPrice: 949 }));
    mockApi.getProduct.mockResolvedValue(details({ price: 949 }));
    await fireEvent.press(addButton(screen));
    expect(await screen.findByText("Added 1 to your cart. The price is now ₹949.")).toBeTruthy();
    await waitFor(() => expect(screen.getByTestId("product-price")).toHaveTextContent("₹949"));
  });

  it("leaves the acceptance of a changed price to the cart", async () => {
    mockApi.getProduct.mockResolvedValue(details({ price: 949 }));
    mockApi.addCartItem.mockResolvedValue(cart(3, { unitPrice: 899, currentUnitPrice: 949, priceChanged: true }));
    const screen = await show();
    await ready(screen);
    await fireEvent.press(addButton(screen));
    expect(await screen.findByText("Added 1 to your cart. The price has changed since you first added this product. Please check it in your cart.")).toBeTruthy();
  });

  it("changes nothing while an order is open", async () => {
    mockStorage.set("dharma.checkout-attempt.customer-1", JSON.stringify({ customerId: "customer-1", addressId: "work", idempotencyKey: "stored-key", state: "unconfirmed" }));
    const screen = await show();
    expect(await screen.findByTestId("pending-order-notice")).toBeTruthy();
    expect(addButton(screen).props.accessibilityState.disabled).toBe(true);
    await fireEvent.press(addButton(screen));
    expect(mockApi.addCartItem).not.toHaveBeenCalled();
  });
});

describe("product details: ways in and out", () => {
  const route = { pathname: "/(protected)/samagri/[productId]", params: { productId: "kit-1" } };

  it("opens from a product on Home", async () => {
    const screen = await showScreen(<HomeScreen />);
    await fireEvent.press(within(await screen.findByTestId("products-grid")).getByTestId("open-product-kit-1"));
    expect(mockRouter.push).toHaveBeenCalledTimes(1);
    expect(mockRouter.push).toHaveBeenCalledWith(route);
    expect(mockApi.addCartItem).not.toHaveBeenCalled();
  });

  it("opens from the product list by the card, which includes the photo", async () => {
    mockParams = {};
    const screen = await showScreen(<SamagriScreen />);
    const card = await screen.findByLabelText("Griha Pravesh Kit, ₹749, view details");
    expect(within(card).getByTestId(/photo|image-placeholder/, { includeHiddenElements: true })).toBeTruthy();
    await fireEvent.press(card);
    expect(mockRouter.push.mock.calls).toEqual([[route]]);
  });

  it("opens from Categories through the list of the category", async () => {
    const categories = await showScreen(<CategoriesScreen />);
    await fireEvent.press(await categories.findByTestId("category-cat-kits"));
    const [target] = mockRouter.push.mock.calls[0];
    expect(target).toEqual({ pathname: "/(protected)/samagri", params: { categoryId: "cat-kits" } });
    await categories.unmount();

    mockParams = target.params;
    const list = await showScreen(<SamagriScreen />);
    await fireEvent.press(await list.findByTestId("open-product-kit-1"));
    expect(mockRouter.push).toHaveBeenLastCalledWith(route);
  });

  it("goes back to where the customer came from, or to Home if the product was opened directly", async () => {
    mockRouter.canGoBack.mockReturnValue(true);
    const screen = await show();
    await ready(screen);
    await fireEvent.press(screen.getByLabelText("Go back"));
    expect(mockRouter.back).toHaveBeenCalledTimes(1);
    expect(mockRouter.replace).not.toHaveBeenCalled();
    mockRouter.canGoBack.mockReturnValue(false);
    await fireEvent.press(screen.getByLabelText("Go back"));
    expect(mockRouter.back).toHaveBeenCalledTimes(1);
    expect(mockRouter.replace).toHaveBeenCalledWith("/(protected)/home");
  });
});
