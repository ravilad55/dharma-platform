import { labelOf } from "../labels";
import type {
  FoodFulfilment,
  FoodOrderEvent,
  FoodOrderStatus,
  FoodOrderStep,
  FoodPaymentMethod,
  FoodPaymentStatus,
} from "./types";

export const orderStatusLabels: Record<FoodOrderEvent["status"], string> = {
  pending_payment: "Waiting for payment",
  placed: "New",
  accepted: "Accepted",
  preparing: "Preparing",
  ready_for_pickup: "Ready for pickup",
  ready_for_dispatch: "Ready for dispatch",
  dispatched: "Dispatched",
  completed: "Completed",
  rejected: "Rejected",
  expired: "Expired",
  cancelled: "Cancelled",
};

export const fulfilmentLabels: Record<FoodFulfilment, string> = {
  delivery: "Delivery",
  takeaway: "Takeaway",
};

export const paymentMethodLabels: Record<FoodPaymentMethod, string> = {
  cod: "Cash",
  online: "Online",
};

const paymentStatusLabels: Record<FoodPaymentStatus, string> = {
  pending: "Not paid",
  initiated: "Payment started",
  succeeded: "Paid",
  failed: "Payment failed",
  cancelled: "Payment cancelled",
  refund_pending: "Refund pending",
  refunded: "Refunded",
};

/** Nobody records cash, so it is said how it is paid and never that it was. */
export function paymentText(
  method: FoodPaymentMethod,
  status: FoodPaymentStatus,
  fulfilment: FoodFulfilment,
): string {
  if (method === "cod") return fulfilment === "delivery" ? "Cash on delivery" : "Cash at pickup";
  return `Online: ${labelOf(paymentStatusLabels, status).toLowerCase()}`;
}

export const stepLabels: Record<FoodOrderStep, string> = {
  accept: "Accept",
  reject: "Reject",
  start_preparing: "Start preparing",
  ready_for_pickup: "Ready for pickup",
  ready_for_dispatch: "Ready for dispatch",
  dispatch: "Dispatch",
  complete: "Complete",
  cancel: "Cancel order",
};

/** What became of a step, for the notice afterwards. */
export const stepDone: Record<FoodOrderStep, string> = {
  accept: "was accepted",
  reject: "was rejected",
  start_preparing: "is being prepared",
  ready_for_pickup: "is ready for pickup",
  ready_for_dispatch: "is ready for dispatch",
  dispatch: "was dispatched",
  complete: "is completed",
  cancel: "was cancelled",
};

export const rejectionReasonLabels: Record<string, string> = {
  too_busy: "Too busy",
  item_unavailable: "A dish is not available",
  closing_soon: "Closing soon",
  cannot_deliver: "Cannot deliver to this address",
  other: "Other",
};

export const cancellationReasonLabels: Record<string, string> = {
  customer_request: "The customer asked for it",
  customer_unreachable: "The customer cannot be reached",
  not_collected: "Not collected",
  cannot_fulfil: "The order cannot be fulfilled",
  other: "Other",
};

const systemReasonLabels: Record<string, string> = {
  not_accepted_in_time: "Not accepted in time",
  not_paid_in_time: "Not paid in time",
};

export function endReasonLabel(reason: string): string {
  return labelOf(
    { ...cancellationReasonLabels, ...rejectionReasonLabels, ...systemReasonLabels },
    reason,
  );
}

export const actorLabels: Record<FoodOrderEvent["actor"], string> = {
  customer: "Customer",
  partner: "Outlet",
  system: "Automatic",
};

export function statusText(status: FoodOrderStatus | "pending_payment"): string {
  return labelOf(orderStatusLabels, status);
}
