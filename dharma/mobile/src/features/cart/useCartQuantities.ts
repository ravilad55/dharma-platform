import { useQuery } from "@tanstack/react-query";

import { addCartItem, type Cart, getCart, removeCartItem, updateCartItem } from "../../api/cart";
import { getCartChangeErrorMessage } from "./cartErrors";
import { useCartMutation } from "./useCartMutation";

type Change = { productId: string; itemId?: string; quantity: number };
type Callbacks = { onSuccess?: (cart: Cart) => void; onError?: () => void };

/** Adding products from a list and changing their quantity. Everything stays as it is while an order is open. */
export function useCartQuantities() {
  const cart = useQuery({ queryKey: ["cart"], queryFn: getCart });
  const { mutation, change, locked } = useCartMutation(({ productId, itemId, quantity }: Change) =>
    !itemId ? addCartItem(productId, quantity) : quantity <= 0 ? removeCartItem(itemId) : updateCartItem(itemId, quantity)
  );
  const lineOf = (productId: string) => cart.data?.items.find((line) => line.productId === productId);

  return {
    cart,
    disabled: mutation.isPending || locked,
    locked,
    errorMessage: mutation.isError ? getCartChangeErrorMessage(mutation.error) : null,
    quantityOf: (productId: string) => lineOf(productId)?.quantity ?? 0,
    /** The product that is being added at the moment. */
    addingProductId: mutation.isPending && !mutation.variables.itemId ? mutation.variables.productId : null,
    /** Adds units to what is already in the cart; the server does the sum. */
    addToCart: (productId: string, quantity: number, callbacks?: Callbacks) => change({ productId, quantity }, callbacks),
    changeQuantity: (productId: string, by: number) => {
      const line = lineOf(productId);
      if (!line && by < 0) return;
      change({ productId, itemId: line?.id, quantity: (line?.quantity ?? 0) + by });
    },
  };
}
