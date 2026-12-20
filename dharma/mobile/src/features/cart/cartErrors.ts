import { getErrorCode, getErrorMessage, getErrorStatus } from "../../api/errors";

const messagesByCode: Record<string, string> = {
  cart_item_not_found: "This product is no longer in your cart.",
  cart_concurrent: "Your cart is being updated. Please try again in a moment.",
  cart_shop_conflict: "Your cart has products from another shop. Please clear your cart first.",
  cart_price_changed: "The price has changed again. Please check the new price.",
  product_unavailable: "This product is no longer available.",
  product_not_found: "This product is no longer available.",
  invalid_quantity: "This quantity is not possible.",
};

/** The text for a refused cart change. The server's title is the same for every reason, so the code decides. */
export function getCartChangeErrorMessage(error: unknown): string {
  const code = getErrorCode(error);
  return code && Object.hasOwn(messagesByCode, code) ? messagesByCode[code] : getErrorMessage(error, "Unable to update your cart.");
}

/** The cart on the screen is not the one the server has. */
export function isCartOutdated(error: unknown): boolean {
  const status = getErrorStatus(error);
  return status === 404 || status === 409;
}
