import { useRef } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";

import type { Cart } from "../../api/cart";
import { getErrorStatus } from "../../api/errors";
import { useCheckout } from "../orders/checkoutStore";
import { isCartOutdated } from "./cartErrors";

/**
 * One change of the cart at a time, and none while an order is open. Every answer is the whole cart as the server has it now, so it replaces
 * the one on the screen.
 */
export function useCartMutation<Change>(send: (change: Change) => Promise<Cart>) {
  const queryClient = useQueryClient();
  const { locked } = useCheckout();
  // Two taps can come before the buttons are drawn as disabled. The second one must not change the cart again.
  const changing = useRef(false);
  const mutation = useMutation({
    mutationFn: send,
    onMutate: () => {
      // A cart that was requested before this change must not replace the one after it.
      if (queryClient.getQueryData(["cart"])) void queryClient.cancelQueries({ queryKey: ["cart"] });
    },
    onSuccess: (cart: Cart) => {
      queryClient.setQueryData(["cart"], cart);
    },
    onError: (error) => {
      // Without a clear answer the change may still have been saved: show what the server has.
      if (isCartOutdated(error) || (getErrorStatus(error) ?? 500) >= 500) void queryClient.invalidateQueries({ queryKey: ["cart"] });
    },
    onSettled: () => {
      changing.current = false;
    },
  });
  const change = (variables: Change, callbacks?: { onSuccess?: (cart: Cart) => void; onError?: () => void }) => {
    if (changing.current || locked) return;
    changing.current = true;
    mutation.mutate(variables, callbacks);
  };
  return { mutation, change, locked };
}
