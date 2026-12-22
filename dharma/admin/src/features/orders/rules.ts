import { normalizeApiError } from "@/api/errors";

import {
  type KnownOrderStatus,
  type OrderActionName,
  OrderStatus,
  type OrderStatusCode,
} from "./types";

/**
 * The action that moves an order forward, by status (Order.IsAllowed on the server). Delivered and Cancelled are final.
 * The server decides in any case; this only leaves out buttons that it would refuse.
 */
const nextActions = new Map<OrderStatusCode, OrderActionName>([
  [OrderStatus.Pending, "confirm"],
  [OrderStatus.Confirmed, "start-processing"],
  [OrderStatus.Processing, "ready"],
  [OrderStatus.ReadyForDelivery, "dispatch"],
  [OrderStatus.OutForDelivery, "deliver"],
]);

/** The statuses in which staff can cancel: nothing is cancelled once it has been dispatched. */
const cancellableStatuses: ReadonlySet<OrderStatusCode> = new Set([
  OrderStatus.Pending,
  OrderStatus.Confirmed,
  OrderStatus.Processing,
  OrderStatus.ReadyForDelivery,
]);

/** What staff can do with an order in this status. */
export function actionsFor(status: OrderStatusCode): OrderActionName[] {
  const actions: OrderActionName[] = [];
  const next = nextActions.get(status);
  if (next) actions.push(next);
  if (cancellableStatuses.has(status)) actions.push("cancel");
  return actions;
}

/** The status each action leads to. */
export const targetStatus: Record<OrderActionName, KnownOrderStatus> = {
  confirm: OrderStatus.Confirmed,
  "start-processing": OrderStatus.Processing,
  ready: OrderStatus.ReadyForDelivery,
  dispatch: OrderStatus.OutForDelivery,
  deliver: OrderStatus.Delivered,
  cancel: OrderStatus.Cancelled,
};

/**
 * What a failed action says about the order.
 * - `uncertain`: no answer, or one that does not say whether the change was saved. Only reading the order can tell.
 * - `busy`: nothing was changed, and the same request may be sent again later.
 * - `invalid`: fields were refused; the form can be corrected.
 * - `refused`: nothing was changed, because the order or the shop is not as the page showed it.
 */
export type ActionFailure = "uncertain" | "busy" | "invalid" | "refused";

export function classifyActionFailure(error: unknown): ActionFailure {
  const { kind, status, code } = normalizeApiError(error);
  if (kind !== "http" || status === undefined || status === 408 || status >= 500) {
    return "uncertain";
  }
  if (code === "order_busy" || status === 429) return "busy";
  if (status === 400 && code === "order_invalid") return "invalid";
  return "refused";
}

const orderNumberPart = /^[A-Za-z0-9-]{1,32}$/;

/**
 * Why a search text is refused, or null. The same characters as on the server, which searches order numbers only. A phone
 * number is refused as well: the text becomes part of web addresses, and those must not hold customer data.
 */
export function searchProblem(text: string): string | null {
  if (text === "") return null;
  if (!orderNumberPart.test(text)) {
    return "Enter part of an order number: at most 32 letters, digits and hyphens.";
  }
  if (/^\d{10,}$/.test(text.replaceAll("-", ""))) {
    return "This looks like a phone number. Search by order number, for example DRM-1a2b3c.";
  }
  return null;
}
