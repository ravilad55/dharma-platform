import type { StatusTone } from "../../design-system";

export type OrderStatusPresentation = {
  label: string;
  tone: StatusTone;
};

/**
 * Presentation-only labels for the server-owned order status codes.
 * The client never invents or changes status; it only renders what the API returns.
 */
const orderStatusPresentations: Record<number, OrderStatusPresentation> = {
  1: { label: "Pending", tone: "pending" },
  2: { label: "Confirmed", tone: "confirmed" },
  3: { label: "Processing", tone: "progress" },
  4: { label: "Ready for Delivery", tone: "progress" },
  5: { label: "Out for Delivery", tone: "progress" },
  6: { label: "Delivered", tone: "delivered" },
  7: { label: "Cancelled", tone: "cancelled" },
};

/**
 * Neutral fallback so a future server status never breaks the screen.
 * The label is always rendered as text, so status is never conveyed by colour alone.
 */
const unknownOrderStatus: OrderStatusPresentation = { label: "Status unavailable", tone: "neutral" };

export const isCancelledOrder = (status: number) => status === 7;

/** An order passes through the statuses 1 to 6 one after the other; only a cancellation ends it early. */
export const orderStepCount = 6;

/** The step that an order has reached, or null if its status is no step. */
export const getOrderStep = (status: number): number | null => (Number.isInteger(status) && status >= 1 && status <= orderStepCount ? status : null);

export function getOrderStatusPresentation(status: number | null | undefined): OrderStatusPresentation {
  if (typeof status !== "number" || !Number.isFinite(status)) return unknownOrderStatus;
  return orderStatusPresentations[status] ?? unknownOrderStatus;
}

/** What a status means, without a promise about when the next one comes. */
const orderStatusDescriptions: Record<number, string> = {
  1: "Waiting for the shop to confirm your order.",
  2: "The shop has confirmed your order.",
  3: "The shop is preparing your order.",
  4: "Your order is ready for delivery.",
  5: "Your order has left the shop.",
  6: "Your order was delivered.",
  7: "This order was cancelled.",
};

export const getOrderStatusDescription = (status: number): string => orderStatusDescriptions[status] ?? "Please check again later.";

/** Every status that the server knows, in the order in which an order passes through them. */
export const orderStatusFilters = Object.entries(orderStatusPresentations).map(([status, { label }]) => ({ status: Number(status), label }));

/** The server lets customers cancel only before the shop has confirmed. It decides again on every request. */
export const canCustomerCancel = (status: number) => status === 1;
