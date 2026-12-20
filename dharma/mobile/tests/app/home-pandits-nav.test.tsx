import React from "react";
import { existsSync } from "fs";
import { join } from "path";
import { act, fireEvent, render, renderHook, waitFor, within } from "@testing-library/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";

import ProtectedLayout from "../../app/(protected)/_layout";
import CategoriesScreen from "../../app/(protected)/categories";
import ProfileScreen from "../../app/(protected)/profile";
import SamagriScreen from "../../app/(protected)/samagri";
import { useAuthStore } from "../../src/auth/store";
import { useCheckoutStore } from "../../src/features/orders/checkoutStore";
import { useOrderReviewStore } from "../../src/features/orders/orderReviewStore";
import { useTabNavigation } from "../../src/hooks/useTabNavigation";

const mockRouter = { push: jest.fn(), replace: jest.fn(), navigate: jest.fn(), dismissTo: jest.fn() };
let mockParams: object = {};
jest.mock("expo-router", () => {
  function Stack() {
    return null;
  }
  Stack.Screen = function Screen() {
    return null;
  };
  return {
    Redirect: () => null,
    Stack,
    useLocalSearchParams: () => mockParams,
    router: {
      push: (...args: unknown[]) => mockRouter.push(...args),
      replace: (...args: unknown[]) => mockRouter.replace(...args),
      navigate: (...args: unknown[]) => mockRouter.navigate(...args),
      dismissTo: (...args: unknown[]) => mockRouter.dismissTo(...args),
    },
  };
});
jest.mock("react-native-safe-area-context", () => ({ SafeAreaView: ({ children }: { children: React.ReactNode }) => children, useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 0, left: 0 }) }));
jest.mock("expo-secure-store", () => ({ isAvailableAsync: async () => true, getItemAsync: async () => null, setItemAsync: jest.fn(), deleteItemAsync: jest.fn() }));

const mockApi = { getCategories: jest.fn(), getProducts: jest.fn() };
jest.mock("../../src/api/catalog", () => ({ getCategories: () => mockApi.getCategories(), getProducts: (...args: unknown[]) => mockApi.getProducts(...args) }));
jest.mock("../../src/api/cart", () => ({ getCart: async () => ({ id: "c", currency: "INR", items: [], total: 0, itemCount: 3 }) }));

let queryClient: QueryClient;
const show = (node: React.ReactElement) => {
  queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={queryClient}>{node}</QueryClientProvider>);
};

beforeEach(() => {
  jest.resetAllMocks();
  mockParams = {};
  useCheckoutStore.setState(useCheckoutStore.getInitialState(), true);
  useAuthStore.setState({ status: "authenticated", user: { id: "usr-1", displayName: "Ravi", scope: "CUSTOMER", sessionId: "sess-1" }, challenge: null, phoneNumber: "" });
  mockApi.getCategories.mockResolvedValue([{ id: "cat-flowers", name: "Flowers", sortOrder: 1 }]);
  mockApi.getProducts.mockResolvedValue({ items: [], page: 1, pageSize: 20, totalCount: 0 });
});
afterEach(() => queryClient?.clear());

describe("bottom tabs", () => {
  it("keep Home below the other tabs", async () => {
    const home = (await renderHook(() => useTabNavigation("home"))).result.current;
    home("home");
    expect(mockRouter.navigate).not.toHaveBeenCalled();
    for (const tab of ["categories", "cart", "orders", "profile"] as const) {
      home(tab);
      expect(mockRouter.navigate).toHaveBeenLastCalledWith(`/(protected)/${tab}`);
    }
    const cart = (await renderHook(() => useTabNavigation("cart"))).result.current;
    cart("orders");
    expect(mockRouter.replace).toHaveBeenCalledWith("/(protected)/orders");
    cart("home");
    expect(mockRouter.dismissTo).toHaveBeenCalledWith("/(protected)/home");
  });

  // Deferred, not removed: the screens stay for the day the feature is switched on.
  it.each(["index", "[panditId]", "select-date", "available-times", "service-selected", "time-selected"])("the pandit route %s still exists", (route) => {
    expect(existsSync(join(__dirname, "../../app/(protected)/pandits", `${route}.tsx`))).toBe(true);
  });
});

describe("Categories", () => {
  it("shows the categories of the backend and opens one", async () => {
    const screen = await show(<CategoriesScreen />);
    await fireEvent.press(await screen.findByTestId("category-cat-flowers"));
    expect(mockRouter.push).toHaveBeenCalledWith({ pathname: "/(protected)/samagri", params: { categoryId: "cat-flowers" } });
    await waitFor(() => expect(screen.getByTestId("tab-cart").props.accessibilityLabel).toBe("Cart, 3 items"));
    expect(screen.getByTestId("tab-categories").props.accessibilityState.selected).toBe(true);
  });

  it("can be loaded again after an error, and says when there are none", async () => {
    mockApi.getCategories.mockRejectedValueOnce(new Error("offline")).mockResolvedValue([]);
    const screen = await show(<CategoriesScreen />);
    await screen.findByTestId("categories-error");
    await fireEvent.press(screen.getByLabelText("Try Again"));
    expect(await screen.findByTestId("categories-empty")).toBeTruthy();
  });
});

describe("product list", () => {
  it("starts with the category or the search it was opened with", async () => {
    mockParams = { categoryId: "cat-flowers" };
    await show(<SamagriScreen />);
    await waitFor(() => expect(mockApi.getProducts).toHaveBeenCalledWith({ categoryId: "cat-flowers", search: undefined, page: 1 }));
    mockParams = { search: "camphor" };
    const screen = await show(<SamagriScreen />);
    await waitFor(() => expect(mockApi.getProducts).toHaveBeenLastCalledWith({ categoryId: undefined, search: "camphor", page: 1 }));
    expect(screen.getByText("Search Results")).toBeTruthy();
  });

  it("offers no made-up categories if the real ones cannot be loaded", async () => {
    mockApi.getCategories.mockRejectedValue(new Error("offline"));
    const screen = await show(<SamagriScreen />);
    await screen.findByText("There are no products here yet.");
    expect(screen.queryByText("Diyas")).toBeNull();
  });
});

describe("Profile", () => {
  it("does not log out until asked to", async () => {
    const logout = jest.fn().mockResolvedValue(undefined);
    useAuthStore.setState({ logout });
    const screen = await show(<ProfileScreen />);
    expect(within(screen.getByTestId("profile-name")).getByText("Ravi")).toBeTruthy();
    await fireEvent.press(screen.getByTestId("logout"));
    await fireEvent.press(screen.getByTestId("logout-stay"));
    expect(screen.queryByTestId("logout-question")).toBeNull();
    await fireEvent.press(screen.getByTestId("logout"));
    expect(logout).not.toHaveBeenCalled();
    // Two taps before the button is drawn as busy.
    const confirm = screen.getByTestId("logout-confirm");
    await act(async () => {
      confirm.props.onClick({ stopPropagation: jest.fn() });
      confirm.props.onClick({ stopPropagation: jest.fn() });
    });
    await waitFor(() => expect(mockRouter.replace).toHaveBeenCalledWith("/(public)/login"));
    expect(logout).toHaveBeenCalledTimes(1);
  });

  it("leaves nothing of the customer for the next one", async () => {
    await show(<ProtectedLayout />);
    queryClient.setQueryData(["cart"], { itemCount: 3 });
    useOrderReviewStore.getState().setSelectedAddressId("home");
    await act(async () => useAuthStore.setState({ status: "unauthenticated", user: null }));
    await waitFor(() => expect(queryClient.getQueryData(["cart"])).toBeUndefined());
    expect(useOrderReviewStore.getState().selectedAddressId).toBeNull();
  });

  it("leads to the orders and the saved addresses, and invents no details", async () => {
    useAuthStore.setState({ user: { id: "customer-1", scope: "CUSTOMER", sessionId: "s" } });
    const screen = await show(<ProfileScreen />);
    expect(screen.getByTestId("profile-name").props.accessibilityLabel).toBe("Name: Not provided");
    for (const absent of [/phone/i, /e-?mail/i, /notification/i]) expect(screen.queryByText(absent)).toBeNull();
    await fireEvent.press(screen.getByLabelText("My Orders"));
    expect(mockRouter.replace).toHaveBeenCalledWith("/(protected)/orders");
    await fireEvent.press(screen.getByLabelText("Saved Addresses"));
    expect(mockRouter.push).toHaveBeenCalledWith("/(protected)/addresses");
  });
});
