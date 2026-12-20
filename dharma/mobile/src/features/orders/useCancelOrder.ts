import { useRef } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";

import { getErrorCode, getErrorStatus } from "../../api/errors";
import { cancelOrder, type OrderDetails, orderStatusCodes } from "../../api/orders";

/** One key for each order, so that a repetition, also after a restart, is the same request for the server. */
export const cancellationKey = (orderId: string) => `cancel-${orderId}`;

export function getCancelErrorMessage(error: unknown): string {
  switch (getErrorCode(error)) {
    case "order_state_conflict":
      return "This order can no longer be cancelled. The shop is already working on it.";
    case "order_not_found":
      return "This order could not be found.";
    case "order_busy":
      return "Your order is being changed right now. Please try again in a moment.";
  }
  const status = getErrorStatus(error);
  if (status === 429) return "Too many requests. Please wait before trying again.";
  if (status === undefined || status >= 500) return "We couldn't confirm the cancellation. Please check the status and try again. Trying again is safe.";
  return "This order could not be cancelled. Please try again.";
}

/** Cancels an order and then shows the state that the server has, whatever it answered. */
export function useCancelOrder(orderId: string) {
  const queryClient = useQueryClient();
  // Two taps can come before the button is drawn as disabled.
  const cancelling = useRef(false);
  const mutation = useMutation({
    mutationFn: () => cancelOrder(orderId, cancellationKey(orderId)),
    // A success means that the order is cancelled, also if it cannot be loaded again right now.
    onSuccess: () => queryClient.setQueryData<OrderDetails>(["order", orderId], (order) => order && { ...order, status: orderStatusCodes.cancelled }),
    onSettled: async () => {
      void queryClient.invalidateQueries({ queryKey: ["orders"] });
      await queryClient.invalidateQueries({ queryKey: ["order", orderId] });
      cancelling.current = false;
    },
  });
  return {
    pending: mutation.isPending,
    succeeded: mutation.isSuccess,
    errorMessage: mutation.isError ? getCancelErrorMessage(mutation.error) : null,
    cancel: () => {
      if (cancelling.current) return;
      cancelling.current = true;
      mutation.mutate();
    },
  };
}
