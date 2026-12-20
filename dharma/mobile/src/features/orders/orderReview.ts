import type { CustomerAddress } from "../../api/addresses";
import { getErrorCode, getErrorStatus, getErrorMessage, type ProblemItem } from "../../api/errors";

/**
 * Resolves which address to use for an order. The server address list is always
 * the source of truth: a previously selected address wins when it still exists,
 * otherwise the API-default address is preselected, and finally the only/last
 * address is used when the customer has exactly one. Returns null when the
 * customer has no saved addresses.
 */
export function selectPreferredAddress(
  addresses: CustomerAddress[],
  preferredAddressId: string | null
): CustomerAddress | null {
  if (preferredAddressId) {
    const preferred = addresses.find((address) => address.id === preferredAddressId);
    if (preferred) return preferred;
  }
  const defaultAddress = addresses.find((address) => address.isDefault);
  if (defaultAddress) return defaultAddress;
  return addresses[0] ?? null;
}

/** These say nothing about an earlier request with the same key, or ask to repeat it (doc 28-C §6.4, §7.2). */
const openCodes = new Set(["cart_concurrent", "order_busy", "order_outcome_unknown"]);

/**
 * Whether the server has settled that this request created no order and will not.
 * Only then may the next order get a new key. No answer, a server error, a
 * sign-in problem, or an answer without the server's code settles nothing.
 */
export function isConclusiveRefusal(error: unknown): boolean {
  const status = getErrorStatus(error);
  // The framework refuses a malformed request without a code, and would refuse the same request every time.
  if (status === 400) return true;
  const code = getErrorCode(error);
  return (status === 404 || status === 409 || status === 422) && code !== undefined && !openCodes.has(code);
}

const messagesByCode: Record<string, string> = {
  cart_empty: "Your cart is empty. If you have just placed an order, you will find it under Orders.",
  cart_not_found: "Your cart is empty. If you have just placed an order, you will find it under Orders.",
  insufficient_stock: "Some products are not available in the quantity you want. Please change your cart.",
  inventory_not_configured: "Some products cannot be ordered at the moment. Please remove them from your cart.",
  product_unavailable: "A product in your cart is no longer available. Please review your cart.",
  product_not_found: "A product in your cart is no longer available. Please review your cart.",
  cart_price_changed: "A price in your cart has changed. Please review your cart.",
  invalid_quantity: "A quantity in your cart cannot be ordered. Please review your cart.",
  cart_concurrent: "Your cart is being updated. Please try again in a moment.",
  order_busy: "We couldn't place your order right now. Please try again in a moment.",
  order_outcome_unknown: "We couldn't confirm your order. Please try again.",
  idempotency_conflict: "This order was already sent. Please check your orders.",
  order_validation: "This delivery address is incomplete. Please choose another address.",
};

/** What to tell the customer about a cart line that the last checkout refused. Null once the quantity fits. */
export function getShortageText(shortages: ProblemItem[], productId: string, quantity: number): string | null {
  const shortage = shortages.find((item) => item.productId === productId);
  if (!shortage || quantity <= shortage.availableQuantity) return null;
  return shortage.availableQuantity <= 0 ? "Not available. Please remove this product." : `Only ${shortage.availableQuantity} available`;
}

/**
 * User-facing error mapping for POST /orders. Internal exception details are
 * never surfaced; the client only renders friendly guidance per status class.
 */
export function getOrderCreateErrorMessage(error: unknown): string {
  const status = getErrorStatus(error);
  const code = getErrorCode(error);
  if (code && Object.hasOwn(messagesByCode, code)) return messagesByCode[code];
  if (status === 409) {
    return "Your cart has changed. Please review your cart again.";
  }
  if (status === 404) {
    return "The delivery address is no longer available. Please choose another address.";
  }
  if (status === 401) {
    return "Your session has expired. Please sign in again.";
  }
  if (status === 429) {
    return "Too many requests. Please wait before trying again.";
  }
  if (error && typeof error === "object" && "code" in error && (error.code === "ECONNABORTED" || error.code === "ETIMEDOUT")) {
    return "Dharma did not answer in time. Please try again.";
  }
  return getErrorMessage(error, "We couldn't place your order. Please check the network and try again.");
}