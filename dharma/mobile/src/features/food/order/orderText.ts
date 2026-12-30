import { getErrorCode, getErrorStatus } from "../../../api/errors";
import type { FoodFulfilment, FoodOrder, FoodOrderSummary, FoodQuote } from "../../../api/foodOrders";
import type { StatusTone } from "../../../design-system";
import { formatMinor } from "../../../utils/money";
import { formatOrderDate } from "../../orders/orderFormat";
import { clockText } from "../foodText";

type AnyOrder = FoodOrder | FoodOrderSummary;

const NOT_ACCEPTED = "not_accepted_in_time";

/** Where the order stands, as the server says. An order counts as accepted only after the restaurant or kitchen has accepted it. */
export function statusText({ status, fulfilment, endReason }: Pick<AnyOrder, "status" | "fulfilment" | "endReason">): { label: string; tone: StatusTone } {
  switch (status) {
    case "pending_payment": return { label: "Waiting for payment", tone: "pending" };
    case "placed": return { label: "Order received", tone: "confirmed" };
    case "accepted": return { label: "Accepted", tone: "progress" };
    case "preparing": return { label: "Being prepared", tone: "progress" };
    case "ready_for_pickup": return { label: "Ready for pickup", tone: "progress" };
    case "ready_for_dispatch": return { label: "Ready for delivery", tone: "progress" };
    case "dispatched": return { label: "On its way", tone: "progress" };
    case "completed": return { label: fulfilment === "delivery" ? "Delivered" : "Collected", tone: "delivered" };
    case "rejected": return { label: "Not accepted", tone: "cancelled" };
    case "expired": return { label: endReason === NOT_ACCEPTED ? "Not accepted in time" : "Not paid in time", tone: "cancelled" };
    case "cancelled": return { label: "Cancelled", tone: "cancelled" };
    default: return { label: "Please check later", tone: "neutral" };
  }
}

/** The restaurant or kitchen still has something to do. */
export const isUnderWay = ({ status }: AnyOrder) => ["placed", "accepted", "preparing", "ready_for_pickup", "ready_for_dispatch", "dispatched"].includes(status);
const isStopped = ({ status }: AnyOrder) => ["rejected", "expired", "cancelled"].includes(status);
/** It ended although it had reached the restaurant or kitchen, so not because of a missing payment. */
export const endedAtOutlet = (order: AnyOrder) => isStopped(order) && Boolean(order.endReason) && order.endReason !== "not_paid_in_time";

const reasons: Record<string, (name: string) => string> = {
  too_busy: (name) => `${name} has too many orders at the moment and did not accept yours.`,
  item_unavailable: (name) => `${name} did not accept the order, because a dish is not available.`,
  closing_soon: (name) => `${name} did not accept the order, because it is closing soon.`,
  cannot_deliver: (name) => `${name} did not accept the order, because it cannot deliver it to your address.`,
  customer_request: (name) => `${name} cancelled the order, because you asked for it.`,
  customer_unreachable: (name) => `${name} cancelled the order, because it could not reach you.`,
  not_collected: (name) => `${name} cancelled the order, because it was not collected.`,
  cannot_fulfil: (name) => `${name} had to cancel the order, because it cannot be prepared or handed over.`,
};

/** What the state means for the customer. The words are fixed: what a restaurant writes about an order is never shown. */
export function progressText(order: FoodOrder): string | null {
  const { name } = order.outlet;
  switch (order.status) {
    case "placed": return `${name} has not accepted the order yet. This page changes by itself.`;
    case "accepted": return `${name} has accepted the order.`;
    case "preparing": return `${name} is preparing your order.`;
    case "ready_for_pickup": return "You can collect your order.";
    case "ready_for_dispatch": return "Your order is ready and waits to be sent out.";
    case "dispatched": return "Your order has left the kitchen.";
    case "rejected": return reasons[order.endReason ?? ""]?.(name) ?? `${name} did not accept the order.`;
    case "expired": return order.endReason === NOT_ACCEPTED ? `${name} did not accept the order in time, so it has ended. You can order again at any time.` : "The order was not paid in time, so it was not passed on. You can order again at any time.";
    case "cancelled": return reasons[order.endReason ?? ""]?.(name) ?? (order.endReason === "other" ? `${name} cancelled the order.` : "This order will not be prepared.");
    default: return null;
  }
}

/** The name of a step in the history. Online orders begin with their payment. */
export const momentTitle = (order: FoodOrder, status: string) => (status === "pending_payment" ? "Ordered" : statusText({ ...order, status }).label);

export const fulfilmentText = (fulfilment: FoodFulfilment) => (fulfilment === "delivery" ? "Delivery" : "Takeaway");
export const methodText = ({ paymentMethod, fulfilment }: { paymentMethod: string; fulfilment: FoodFulfilment }) =>
  paymentMethod === "online" ? "Online payment" : fulfilment === "delivery" ? "Cash on delivery" : "Cash at pickup";

/** Where the money stands, as the server says. An unknown state claims nothing. */
export function paymentText(order: AnyOrder): string {
  if (order.paymentInReview) return endedAtOutlet(order) ? "Payment received. The order has ended, so Dharma is checking the payment." : "Payment received, but not for a valid order. Dharma is checking it.";
  // Nobody records cash, so nothing here says that it was paid.
  if (order.paymentMethod === "cod" && isStopped(order)) return "Nothing to pay";
  if (order.paymentMethod === "cod" && order.status === "completed") return methodText(order);
  if (order.paymentMethod === "cod" && order.paymentStatus === "pending") return order.fulfilment === "delivery" ? "To be paid in cash on delivery" : "To be paid in cash when you collect";
  switch (order.paymentStatus) {
    case "pending": return "Not paid yet";
    case "initiated": return "Not confirmed yet";
    case "succeeded": return "Paid";
    case "failed": return "The last payment failed";
    case "cancelled": return "Not paid";
    case "refund_pending": return "Refund in progress";
    case "refunded": return "Refunded";
    default: return "Please check later";
  }
}

/** Time of the device, for example "2:05 pm". */
export function timeText(value: string | null): string {
  const date = new Date(value ?? "");
  return Number.isNaN(date.getTime()) ? "" : clockText(`${date.getHours()}:${date.getMinutes()}`);
}
export const momentText = (value: string) => [formatOrderDate(value), timeText(value)].filter(Boolean).join(", ");

/** What stands in the way of an order. An unknown reason is still a reason. */
export function blockerText(blocker: string, quote: FoodQuote): string {
  const { name } = quote.outlet;
  switch (blocker) {
    case "outlet_unavailable": return `${name} is not available any more.`;
    case "outlet_closed": return `${name} is closed at the moment.`;
    case "outlet_not_taking_orders": return `${name} takes no orders at the moment.`;
    case "fulfilment_not_offered": return quote.fulfilment === "delivery" ? `${name} does not deliver at the moment.` : `${name} offers no takeaway at the moment.`;
    case "address_invalid": return "This address has no valid PIN code. Please choose another one.";
    case "pin_not_served": return `${name} does not deliver to ${quote.address?.postalCode ?? "this PIN code"}.${quote.address ? " Please choose another address, or takeaway if it is offered." : ""}`;
    case "items_unavailable": return "Some dishes cannot be ordered now. Please change your food cart.";
    case "minimum_not_reached": return `Delivery needs dishes for at least ${formatMinor(quote.minimumOrderMinor, quote.currency)}.`;
    default: return "This order is not possible at the moment.";
  }
}

export const cashProblemText = (quote: FoodQuote) =>
  quote.payment.cashProblem === "cod_limit_exceeded" && quote.payment.cashMaximumMinor !== null ? `Only for orders up to ${formatMinor(quote.payment.cashMaximumMinor, quote.currency)}` : `${quote.outlet.name} takes no cash`;

const changed = "Something has changed since you saw this page. Please check the order again.";
const refusals: Record<string, string> = {
  food_quote_not_found: changed,
  food_quote_expired: changed,
  food_quote_changed: changed,
  food_quote_not_confirmed: changed,
  food_quote_used: "This order was already placed. You find it under My Orders.",
  idempotency_conflict: "This order was already sent. Please check your food orders.",
  food_cart_empty: "Your food cart is empty. If you have just ordered, you find the order under My Orders.",
  food_cart_expired: "Your food cart has expired.",
  address_not_found: "This address is not available any more. Please choose another one.",
  address_incomplete: "This address is incomplete. Please complete it or choose another one.",
  account_not_eligible: "Your account cannot order food at the moment.",
  food_orders_disabled: "Food cannot be ordered yet. Your food cart is kept.",
  cod_not_offered: "This place takes no cash at the moment. Please choose again how to pay.",
  cod_limit_exceeded: "This order is too large for cash. Please choose again how to pay.",
  online_payment_unavailable: "Online payment is not available at the moment. Please choose again how to pay.",
  food_order_not_payable: "This order cannot be paid any more.",
  payment_window_over: "The time to pay is over.",
  payment_attempts_exhausted: "This order cannot be paid any more, because too many payments have failed. It ends by itself, and you can order again.",
  payment_outcome_unknown: "The payment service did not answer. Please try again.",
  payment_busy: "Please try again in a moment.",
};

/** Never the text of the error itself. */
export function orderProblemText(error: unknown, fallback: string): string {
  const text = refusals[getErrorCode(error) ?? ""];
  if (text) return text;
  const status = getErrorStatus(error);
  if (status === undefined) return `${fallback} Please check your connection.`;
  return status === 429 ? "Too many requests. Please try again shortly." : `${fallback} Please try again in a moment.`;
}
