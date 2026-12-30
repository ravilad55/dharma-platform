import api from "./client";

// Checkout, orders and payments of food (docs/architecture/33 to 35). They are not those of Pooja Samagri. No amount is ever sent: all of them come from the server.

export type FoodFulfilment = "delivery" | "takeaway";
export type FoodPaymentMethod = "cod" | "online";
export type FoodTaxes = { mode: string; addedMinor: number; components: { name: string; amountMinor: number; isIncluded: boolean }[] };
/** The address is null for a cloud kitchen: its street is never shown. */
export type FoodCollection = { address: { line1: string; line2: string | null; postalCode: string } | null; instructions: string | null };
export type FoodAmounts = { currency: string; itemsMinor: number; deliveryFeeMinor: number; taxes: FoodTaxes };

export type FoodQuoteLine = {
  id: string;
  itemId: string;
  name: string;
  sizeName: string | null;
  addOns: { id: string; name: string; priceMinor: number | null }[];
  quantity: number;
  /** Why the dish cannot be ordered now, as in the cart. The prices are null then. */
  problem: string | null;
  unitPriceMinor: number | null;
  previousUnitPriceMinor: number | null;
  lineTotalMinor: number | null;
};
export type FoodQuote = FoodAmounts & {
  /** Null if blocked. */
  quoteId: string | null;
  status: "ready" | "needs_confirmation" | "blocked";
  expiresAt: string | null;
  cartVersion: number;
  outlet: { id: string; name: string; kind: string | null };
  fulfilment: FoodFulfilment;
  address: { id: string; postalCode: string } | null;
  collection: FoodCollection | null;
  items: FoodQuoteLine[];
  totalMinor: number | null;
  previousTotalMinor: number | null;
  minimumOrderMinor: number;
  payment: { cashOnDelivery: boolean; cashProblem: string | null; cashMaximumMinor: number | null; online: boolean };
  /** The server can add reasons. */
  blockers: string[];
  warnings: string[];
};

/** Both can get new values, so an unknown one must not sound like a success. */
export type FoodOrderStatus = "pending_payment" | "placed" | "accepted" | "preparing" | "ready_for_pickup" | "ready_for_dispatch" | "dispatched" | "completed" | "rejected" | "expired" | "cancelled" | (string & {});
export type FoodPaymentStatus = "pending" | "initiated" | "succeeded" | "failed" | "cancelled" | "refund_pending" | "refunded" | (string & {});
type FoodOrderHead = {
  id: string;
  reference: string;
  status: FoodOrderStatus;
  paymentMethod: FoodPaymentMethod;
  paymentStatus: FoodPaymentStatus;
  /** Money has arrived that does not pay this order. */
  paymentInReview: boolean;
  /** Why it ended without being completed: a code, never the words of the restaurant. */
  endReason?: string | null;
  createdAt: string;
  fulfilment: FoodFulfilment;
  totalMinor: number;
};
export type FoodOrderLine = { itemId: string; name: string; sizeName: string | null; addOns: { name: string }[]; quantity: number; unitPriceMinor: number; lineTotalMinor: number };
/** Recorded by the server when it happened. */
export type FoodOrderMoment = { status: FoodOrderStatus; at: string };
export type FoodOrder = FoodOrderHead & FoodAmounts & {
  /** The oldest first. */
  history?: FoodOrderMoment[];
  /** Null for cash. */
  paymentExpiresAt: string | null;
  outlet: { id: string; name: string; kind: string };
  contact: { name: string | null; phone: string };
  address: { line1: string; line2: string | null; city: string; state: string; postalCode: string; country: string } | null;
  collection: FoodCollection | null;
  items: FoodOrderLine[];
};
export type FoodOrderSummary = FoodOrderHead & { currency: string; outletName: string; itemCount: number };
export type FoodOrderPage = { items: FoodOrderSummary[]; page: number; pageSize: number; totalCount: number };
/** What the component of the payment provider needs. There is no secret in it. */
export type FoodPaymentStart = { orderId: string; attemptId: string; provider: string; gatewayOrderId: string; amountMinor: number; currency: string; expiresAt: string; clientFields: Record<string, string> };

const ORDERS = "/food/orders";
const orderPath = (orderId: string) => `${ORDERS}/${encodeURIComponent(orderId)}`;
const settings = { timeout: 15_000 };
/** The server may have to ask the payment provider, which it does for at most ten seconds. */
const patient = { timeout: 30_000 };

export const getFoodQuote = async (request: { fulfilment: FoodFulfilment; addressId?: string }, signal?: AbortSignal) => (await api.post<FoodQuote>("/food/checkout/quote", request, { ...settings, signal })).data;
export const confirmFoodQuote = async (quoteId: string) => (await api.post<FoodQuote>(`/food/checkout/quotes/${encodeURIComponent(quoteId)}/confirm`, undefined, settings)).data;
/** The same key always means the same order. */
export const createFoodOrder = async (request: { quoteId: string; paymentMethod: FoodPaymentMethod }, idempotencyKey: string) =>
  (await api.post<FoodOrder>(ORDERS, request, { ...patient, headers: { "Idempotency-Key": idempotencyKey } })).data;
export const getFoodOrders = async (page: number, signal?: AbortSignal) => (await api.get<FoodOrderPage>(ORDERS, { ...settings, params: { page, pageSize: 20 }, signal })).data;
export const getFoodOrder = async (orderId: string, signal?: AbortSignal) => (await api.get<FoodOrder>(orderPath(orderId), { ...settings, signal })).data;
export const startFoodPayment = async (orderId: string) => (await api.post<FoodPaymentStart>(`${orderPath(orderId)}/payment`, undefined, patient)).data;
/** The server asks the provider. Its answer is the only thing that says whether an order is paid. */
export const checkFoodPayment = async (orderId: string, signal?: AbortSignal) => (await api.post<FoodOrder>(`${orderPath(orderId)}/payment/check`, undefined, { ...patient, signal })).data;
