import type { AxiosError } from "axios";

import api from "./client";
import type { FoodAvailability } from "./food";

// The food cart (docs/architecture/32-food-cart.md). It is not the cart of Pooja Samagri. Prices and totals always come from the server.

export type FoodCartLine = {
  id: string;
  itemId: string;
  name: string;
  sizeId: string | null;
  sizeName: string | null;
  addOns: { id: string; name: string }[];
  quantity: number;
  /** Why the dish cannot be ordered now. The server can add reasons. */
  problem: string | null;
  /** Null with a problem. */
  unitPriceMinor: number | null;
  /** The price when the dish was added, if it was another one. */
  previousUnitPriceMinor: number | null;
  lineTotalMinor: number | null;
};
export type FoodCart = {
  version: number;
  status: "empty" | "active" | "expired";
  currency: string;
  outlet: { id: string; name: string; isListed: boolean; takeaway: FoodAvailability; delivery: FoodAvailability } | null;
  items: FoodCartLine[];
  itemCount: number;
  /** Of the dishes without a problem. */
  subtotalMinor: number;
  isReady: boolean;
  expiresAt: string | null;
};
/** The cart that would be lost. `version` is sent back only after the customer has agreed. */
export type FoodCartConflict = { version: number; outletId: string; outletName: string; itemCount: number; isExpired: boolean };
export type NewFoodCartItem = { outletId: string; itemId: string; sizeId: string | null; addOnIds: string[]; quantity: number; replaceVersion?: number };

const CART = "/food/cart";
const linePath = (lineId: string) => `${CART}/items/${encodeURIComponent(lineId)}`;
const settings = { timeout: 15_000 };

export const getFoodCart = async (signal?: AbortSignal) => (await api.get<FoodCart>(CART, { ...settings, signal })).data;
export const addFoodCartItem = async (item: NewFoodCartItem) => (await api.post<FoodCart>(`${CART}/items`, item, settings)).data;
export const setFoodCartQuantity = async (lineId: string, quantity: number) => (await api.put<FoodCart>(linePath(lineId), { quantity }, settings)).data;
export const removeFoodCartItem = async (lineId: string) => (await api.delete<FoodCart>(linePath(lineId), settings)).data;
export const clearFoodCart = async () => (await api.delete<FoodCart>(CART, settings)).data;

/** Null unless the server has described the cart that stands in the way. */
export function getFoodCartConflict(error: unknown): FoodCartConflict | null {
  const cart = (error as AxiosError<{ cart?: Partial<FoodCartConflict> }> | null)?.response?.data?.cart;
  return typeof cart?.version === "number" && typeof cart.outletName === "string" && typeof cart.itemCount === "number" ? (cart as FoodCartConflict) : null;
}
