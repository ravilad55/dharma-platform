import { acceptCartItemPrice, type CartItem, clearCart, removeCartItem, updateCartItem } from "../../api/cart";
import { getCartChangeErrorMessage } from "./cartErrors";
import { useCartMutation } from "./useCartMutation";

type Change =
  | { kind: "quantity"; itemId: string; quantity: number }
  | { kind: "remove"; itemId: string }
  | { kind: "price"; itemId: string; unitPrice: number }
  | { kind: "clear"; itemId?: undefined };

function send(change: Change) {
  switch (change.kind) {
    case "quantity":
      return updateCartItem(change.itemId, change.quantity);
    case "remove":
      return removeCartItem(change.itemId);
    case "price":
      return acceptCartItemPrice(change.itemId, change.unitPrice);
    case "clear":
      return clearCart();
  }
}

/** Every change of the lines in the cart, for the cart and the checkout. They share one guard, so they can never overlap. */
export function useCartChanges() {
  const { mutation, change, locked } = useCartMutation(send);
  const message = mutation.isError ? getCartChangeErrorMessage(mutation.error) : null;
  const acceptedItemId = mutation.variables?.kind === "price" ? mutation.variables.itemId : null;

  return {
    pending: mutation.isPending,
    disabled: mutation.isPending || locked,
    /** The line whose new price is being agreed to at the moment. */
    acceptingItemId: mutation.isPending ? acceptedItemId : null,
    /** Why the last change did not happen. With an item: its new price was not accepted. */
    error: message ? { message, priceOfItemId: acceptedItemId } : null,
    changeQuantity: (item: CartItem, quantity: number) => {
      if (quantity >= 1 && quantity !== item.quantity) change({ kind: "quantity", itemId: item.id, quantity });
    },
    remove: (item: CartItem) => change({ kind: "remove", itemId: item.id }),
    clear: () => change({ kind: "clear" }),
    /** Agrees to exactly the price that the customer sees. If it has changed once more, the server refuses. */
    acceptPrice: (item: CartItem, onAccepted?: () => void) =>
      change({ kind: "price", itemId: item.id, unitPrice: item.currentUnitPrice }, { onSuccess: onAccepted }),
  };
}

export type CartChanges = ReturnType<typeof useCartChanges>;
