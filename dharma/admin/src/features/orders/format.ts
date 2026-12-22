import { toOffsetDateTime } from "@/features/inventory/format";

import {
  type CancellationReason,
  type OrderActionName,
  OrderStatus,
  type OrderStatusCode,
} from "./types";

const statusLabels = new Map<OrderStatusCode, string>([
  [OrderStatus.Pending, "Pending"],
  [OrderStatus.Confirmed, "Confirmed"],
  [OrderStatus.Processing, "Processing"],
  [OrderStatus.ReadyForDelivery, "Ready"],
  [OrderStatus.OutForDelivery, "Dispatched"],
  [OrderStatus.Delivered, "Delivered"],
  [OrderStatus.Cancelled, "Cancelled"],
]);

/** A status the portal does not know is never guessed into a known one. */
export function statusLabel(status: OrderStatusCode): string {
  return statusLabels.get(status) ?? `Unknown status (${status})`;
}

export const actionLabels: Record<OrderActionName, string> = {
  confirm: "Confirm order",
  "start-processing": "Start processing",
  ready: "Mark ready",
  dispatch: "Dispatch order",
  deliver: "Mark as Delivered",
  cancel: "Cancel order",
};

export const cancellationReasonLabels: Record<CancellationReason, string> = {
  customer_request: "Customer request",
  out_of_stock: "Out of stock",
  address_not_served: "Address not served",
  suspected_abuse: "Suspected abuse",
  other: "Other",
};

/** Reasons of a status change: those of staff, and the two of the system. */
const historyReasonLabels = new Map<string, string>([
  ...Object.entries(cancellationReasonLabels),
  ["reservation_expired", "Not confirmed in time"],
  ["shop_inactive", "Shop inactive"],
]);

/** Null for a text without a known code: only codes are shown, never free text. */
export function historyReasonLabel(reason: string | null): string | null {
  return (reason && historyReasonLabels.get(reason)) || null;
}

/** Midnight at the start of a day ("2026-12-21") in the browser's time zone, with its offset, `addDays` later. */
export function startOfDay(day: string, addDays = 0): string | null {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(day);
  if (!match || !toOffsetDateTime(`${day}T12:00`)) return null;
  const date = new Date(Number(match[1]), Number(match[2]) - 1, Number(match[3]) + addDays);
  const pad = (value: number, length = 2) => String(value).padStart(length, "0");
  const local = `${pad(date.getFullYear(), 4)}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
  // Where the clocks change at midnight, the day starts later.
  return toOffsetDateTime(`${local}T00:00`) ?? toOffsetDateTime(`${local}T01:00`);
}
