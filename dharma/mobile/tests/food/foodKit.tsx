import React from "react";
import { AxiosError, type InternalAxiosRequestConfig } from "axios";
import { act, configure, render } from "@testing-library/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";

import api from "../../src/api/client";
import type { CustomerAddress } from "../../src/api/addresses";
import type { FoodDish, FoodDishDetails, FoodMenu, FoodOutlet, FoodOutletDetails } from "../../src/api/food";
import type { FoodCart, FoodCartLine } from "../../src/api/foodCart";
import type { FoodOrder, FoodOrderSummary, FoodQuote, FoodQuoteLine } from "../../src/api/foodOrders";
import { useAuthStore } from "../../src/auth/store";
import { useFoodPinStore } from "../../src/features/food/pinStore";
import { useFoodAddressStore } from "../../src/features/food/order/foodAddress";
import { useFoodPlacing } from "../../src/features/food/order/placeOrder";
import { useOrderReviewStore } from "../../src/features/orders/orderReviewStore";

// The screens, their queries and the API client are real. Only the network is replaced, so the tests also see addresses and parameters.

export const KITCHEN = "11111111-1111-4111-8111-111111111111";
export const RESTAURANT = "22222222-2222-4222-8222-222222222222";
export const THALI = "33333333-3333-4333-8333-333333333333";
export const RICE = "44444444-4444-4444-8444-444444444444";
export const picture = (outletId: string, itemId: string) => `/api/v1/food/outlets/${outletId}/menu/items/${itemId}/image?v=ab12cd34`;

export const outletCard = (changes: Partial<FoodOutlet> = {}): FoodOutlet => ({
  id: RESTAURANT, name: "Example Restaurant", kind: "restaurant", description: null, area: { city: "Pune", state: "Maharashtra" },
  services: { dineIn: true, takeaway: true, delivery: true }, opening: { isOpen: true, closesAt: null, opensAt: null }, takeaway: "available", delivery: "pin_required", ...changes,
});
export const outletDetails = (changes: Partial<FoodOutletDetails> = {}): FoodOutletDetails => ({
  ...outletCard(), address: { line1: "1 Example Road", line2: null, postalCode: "411038" }, hours: [{ day: "monday", opensAt: "18:00", closesAt: "01:00" }], closure: null, fssaiNumber: "10012345678901", ...changes,
});
export const dish = (changes: Partial<FoodDish> = {}): FoodDish => ({
  id: THALI, name: "Example Thali", description: "Rice, dal and two vegetables", dietaryMark: "vegetarian", isSoldOut: false, priceMinor: 9000, sizes: [], hasAddOns: false, imageUrl: null, ...changes,
});
export const menuOf = (outletId: string, categories: [string, FoodDish[]][]): FoodMenu => ({ outletId, currency: "INR", categories: categories.map(([name, items]) => ({ id: `cat-${name}`, name, description: null, items })) });
export const dishDetails = (changes: Partial<FoodDishDetails> = {}): FoodDishDetails => ({ outletId: RESTAURANT, categoryId: "c", currency: "INR", dish: dish(), addOnGroups: [], ...changes });

export const cartLine = (changes: Partial<FoodCartLine> = {}): FoodCartLine => ({
  id: "line-1", itemId: THALI, name: "Example Thali", sizeId: null, sizeName: null, addOns: [], quantity: 2, problem: null, unitPriceMinor: 9000, previousUnitPriceMinor: null, lineTotalMinor: 18000, ...changes,
});
/** As the server adds it up. */
export const foodCart = (items: FoodCartLine[] = [cartLine()], changes: Partial<FoodCart> = {}): FoodCart => ({
  version: 1, status: items.length ? "active" : "empty", currency: "INR",
  outlet: items.length ? { id: RESTAURANT, name: "Example Restaurant", isListed: true, takeaway: "available", delivery: "pin_required" } : null,
  items, itemCount: items.reduce((sum, line) => sum + line.quantity, 0), subtotalMinor: items.reduce((sum, line) => sum + (line.lineTotalMinor ?? 0), 0),
  isReady: items.length > 0 && items.every((line) => line.problem === null), expiresAt: items.length ? "2026-12-28T07:30:00Z" : null, ...changes,
});

export const QUOTE = "55555555-5555-4555-8555-555555555555";
export const ORDER = "66666666-6666-4666-8666-666666666666";
const included = { mode: "included_in_prices", addedMinor: 0, components: [] };
export const quoteLine = (changes: Partial<FoodQuoteLine> = {}): FoodQuoteLine => ({ id: "line-1", itemId: THALI, name: "Example Thali", sizeName: null, addOns: [], quantity: 2, problem: null, unitPriceMinor: 9000, previousUnitPriceMinor: null, lineTotalMinor: 18000, ...changes });
/** Amounts that no calculation in the app could give. */
export const foodQuote = (changes: Partial<FoodQuote> = {}): FoodQuote => ({
  quoteId: QUOTE, status: "ready", expiresAt: new Date(Date.now() + 600_000).toISOString(), cartVersion: 1, currency: "INR", outlet: { id: RESTAURANT, name: "Example Restaurant", kind: "restaurant" }, fulfilment: "delivery",
  address: { id: "a1", postalCode: "411038" }, collection: null, items: [quoteLine()], itemsMinor: 18000, deliveryFeeMinor: 3550, taxes: included, totalMinor: 21575, previousTotalMinor: null, minimumOrderMinor: 0,
  payment: { cashOnDelivery: true, cashProblem: null, cashMaximumMinor: null, online: false }, blockers: [], warnings: [], ...changes,
});
export const foodOrder = (changes: Partial<FoodOrder> = {}): FoodOrder => ({
  id: ORDER, reference: "FOOD-ABCDEFGH12", status: "placed", paymentMethod: "cod", paymentStatus: "pending", paymentExpiresAt: null, paymentInReview: false, createdAt: "2026-12-29T09:05:00Z", currency: "INR",
  outlet: { id: RESTAURANT, name: "Example Restaurant", kind: "restaurant" }, fulfilment: "delivery", contact: { name: "Test Customer", phone: "+919100000099" },
  address: { line1: "2 Test Lane", line2: null, city: "Pune", state: "Maharashtra", postalCode: "411038", country: "IN" }, collection: null,
  items: [{ itemId: THALI, name: "Example Thali", sizeName: "Full", addOns: [{ name: "Naan" }], quantity: 2, unitPriceMinor: 9000, lineTotalMinor: 18000 }], itemsMinor: 18000, deliveryFeeMinor: 3550, taxes: included, totalMinor: 21575, ...changes,
});
export const onlineOrder = (changes: Partial<FoodOrder> = {}) => foodOrder({ status: "pending_payment", paymentMethod: "online", paymentExpiresAt: "2026-12-29T09:15:00Z", ...changes });
export const orderSummary = (changes: Partial<FoodOrderSummary> = {}): FoodOrderSummary => ({ id: ORDER, reference: "FOOD-ABCDEFGH12", status: "placed", paymentMethod: "cod", paymentStatus: "pending", paymentInReview: false, createdAt: "2026-12-29T09:05:00Z", fulfilment: "delivery", totalMinor: 21575, currency: "INR", outletName: "Example Restaurant", itemCount: 2, ...changes });

/** The first screen of a file needs up to 1.8 s on an idle computer. With the usual limits of 1 s and 5 s, tests failed while others ran beside them. */
configure({ asyncUtilTimeout: 5000 });
jest.setTimeout(20_000);

type Answer = { status?: number; data?: unknown; wait?: Promise<unknown> } | "offline";
export type Seen = { path: string; query: string; method: string; body?: unknown; key?: string; signal?: AbortSignal };

/** Answers by path. `requests` holds what was really sent, with the parameters as the server would read them. */
export class FakeServer {
  requests: Seen[] = [];
  routes: Record<string, (seen: Seen) => Answer> = {
    "/addresses": () => ({ data: [] }),
    "/food/cart": () => ({ data: foodCart([]) }),
    "/cart": () => ({ data: { id: "c", currency: "INR", items: [], total: 0, itemCount: 0 } }),
  };
  constructor() {
    api.defaults.adapter = async (config: InternalAxiosRequestConfig) => {
      const path = config.url ?? "";
      const seen: Seen = { path, query: api.getUri(config).split("?")[1] ?? "", method: (config.method ?? "get").toUpperCase(), body: typeof config.data === "string" ? JSON.parse(config.data) : undefined, key: config.headers?.get("Idempotency-Key") as string | undefined, signal: config.signal as AbortSignal | undefined };
      this.requests.push(seen);
      // A route for one method, such as "POST /food/cart/items", goes first.
      const answer = (this.routes[`${seen.method} ${path}`] ?? this.routes[path])?.(seen) ?? { status: 404 };
      if (answer === "offline") throw new AxiosError("Network Error", AxiosError.ERR_NETWORK, config);
      if (answer.wait) await answer.wait;
      const response = { data: answer.data, status: answer.status ?? 200, statusText: "", headers: {}, config };
      if (response.status >= 400) throw new AxiosError(`Request failed ${api.getUri(config)}`, undefined, config, undefined, response);
      return response;
    };
  }
  /** The answers of this path wait until the returned function is called. Without it, an answer can be faster than a look at the loading state. */
  hold(path: string) {
    const answer = this.routes[path];
    let send = () => {};
    const wait = new Promise<void>((resolve) => { send = resolve; });
    this.routes[path] = (seen) => ({ ...(answer(seen) as object), wait });
    return () => act(async () => send());
  }
  to = (path: string) => this.requests.filter((request) => request.path === path);
  last = (path: string) => this.to(path).at(-1);
}

export const address = (postalCode: string) => ({ id: "a1", label: "Home", city: "Pune", state: "Maharashtra", postalCode, isDefault: true });
/** With everything that a checkout shows. */
export const fullAddress = (changes: Partial<CustomerAddress> = {}): CustomerAddress => ({ ...address("411038"), contactName: "Test Customer", contactPhone: "+919100000099", addressLine1: "2 Test Lane", country: "IN", createdAtUtc: "", updatedAtUtc: "", ...changes });

let queryClient: QueryClient | undefined;
export const show = (node: React.ReactElement) => {
  queryClient = new QueryClient();
  return render(<QueryClientProvider client={queryClient}>{node}</QueryClientProvider>);
};
type Node = { props?: Record<string, unknown>; children?: unknown[] | null } | string | null;
/** Everything that a customer can read or hear on the screen. */
export function everyWord(screen: { toJSON: () => unknown }): string {
  const walk = (node: Node | Node[]): string[] => {
    if (Array.isArray(node)) return node.flatMap(walk);
    if (node === null || node === undefined) return [];
    if (typeof node === "string") return [node];
    return [String(node.props?.accessibilityLabel ?? ""), String(node.props?.accessibilityHint ?? ""), ...walk((node.children ?? []) as Node[])];
  };
  return walk(screen.toJSON() as Node | Node[]).join("\n");
}
export const currentQueries = () => queryClient!;

/** Signed in, with nothing remembered. */
export function startSession() {
  useAuthStore.setState({ status: "authenticated", user: { id: "u", scope: "CUSTOMER", sessionId: "s" } });
  useFoodPinStore.setState({ typedPin: null, restored: true });
  useOrderReviewStore.getState().setSelectedAddressId(null);
  useFoodAddressStore.getState().choose(null);
  useFoodPlacing.setState({ customerId: null, restore: "loading", attempt: null, sending: false });
}
export const endSession = () => {
  queryClient?.clear();
  queryClient = undefined;
};
