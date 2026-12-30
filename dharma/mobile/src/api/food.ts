import type { AxiosRequestConfig } from "axios";

import api from "./client";

// Restaurants, cloud kitchens and their published menus (docs/architecture/31-food-catalogue.md). Reading only.

export type FoodKind = "restaurant" | "cloud_kitchen";
export type FoodService = "delivery" | "takeaway" | "dine_in";
/** What the server says about takeaway or delivery at this moment. It can add values, so an unknown one must not look like "available". */
export type FoodAvailability = "available" | "pin_required" | "pin_not_served" | "not_offered" | "closed" | "not_taking_orders" | "sold_out" | (string & {});

export type FoodServices = { dineIn: boolean; takeaway: boolean; delivery: boolean };
/** The times are written in the local time of the outlet. `isOpen` is null without opening hours. */
export type FoodOpening = { isOpen: boolean | null; closesAt: string | null; opensAt: string | null };
export type FoodOutlet = {
  id: string;
  name: string;
  kind: FoodKind;
  description: string | null;
  area: { city: string; state: string };
  services: FoodServices;
  opening: FoodOpening;
  takeaway: FoodAvailability;
  /** For the PIN code of the request. */
  delivery: FoodAvailability;
};
/** `closesAt` at or before `opensAt` is on the next day. */
export type FoodPeriod = { day: string; opensAt: string; closesAt: string };
export type FoodOutletDetails = FoodOutlet & {
  /** Only of a restaurant. The server sends no address of a cloud kitchen. */
  address: { line1: string; line2: string | null; postalCode: string } | null;
  hours: FoodPeriod[];
  closure: { from: string; until: string } | null;
  fssaiNumber: string;
};
export type FoodOutletPage = { items: FoodOutlet[]; page: number; pageSize: number; totalCount: number };
export type FoodServiceability = { pin: string; takeaway: FoodAvailability; delivery: FoodAvailability };

export type FoodSize = { id: string; name: string; priceMinor: number; isSoldOut: boolean };
export type FoodDish = {
  id: string;
  name: string;
  description: string | null;
  /** The partner's own statement. */
  dietaryMark: string;
  isSoldOut: boolean;
  /** Null if there are sizes. */
  priceMinor: number | null;
  sizes: FoodSize[];
  hasAddOns: boolean;
  imageUrl: string | null;
};
export type FoodCategory = { id: string; name: string; description: string | null; items: FoodDish[] };
export type FoodMenu = { outletId: string; currency: string; categories: FoodCategory[] };
export type FoodAddOn = { id: string; name: string; priceMinor: number; isSoldOut: boolean };
export type FoodAddOnGroup = { id: string; name: string; minChoices: number; maxChoices: number; addOns: FoodAddOn[] };
export type FoodDishDetails = { outletId: string; categoryId: string; currency: string; dish: FoodDish; addOnGroups: FoodAddOnGroup[] };

export type FoodOutletQuery = { search?: string; kind?: FoodKind; service?: FoodService[]; openNow?: true; pin?: string; deliversToPin?: true; page: number };

const OUTLETS = "/food/outlets";
const outletPath = (outletId: string) => `${OUTLETS}/${encodeURIComponent(outletId)}`;

/** A request without an answer ends, so that the customer sees "Try Again" and not an endless placeholder. */
const read = async <T>(path: string, signal: AbortSignal | undefined, config: AxiosRequestConfig = {}): Promise<T> => (await api.get<T>(path, { timeout: 15_000, signal, ...config })).data;

/** In the order of the server, which knows who can take an order now. */
export const getFoodOutlets = (query: FoodOutletQuery, signal?: AbortSignal) =>
  // Without "indexes: null" a list is sent as service[]=, which the server does not read.
  read<FoodOutletPage>(OUTLETS, signal, { params: { pageSize: 20, ...query }, paramsSerializer: { indexes: null } });

/** Without a PIN code, so the answer stays valid when it changes; {@link getFoodServiceability} tells the rest. */
export const getFoodOutlet = (outletId: string, signal?: AbortSignal) => read<FoodOutletDetails>(outletPath(outletId), signal);
export const getFoodServiceability = (outletId: string, pin: string, signal?: AbortSignal) => read<FoodServiceability>(`${outletPath(outletId)}/serviceability`, signal, { params: { pin } });
export const getFoodMenu = (outletId: string, signal?: AbortSignal) => read<FoodMenu>(`${outletPath(outletId)}/menu`, signal);
export const getFoodDish = (outletId: string, itemId: string, signal?: AbortSignal) => read<FoodDishDetails>(`${outletPath(outletId)}/menu/items/${encodeURIComponent(itemId)}`, signal);
