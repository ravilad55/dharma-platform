/**
 * Contracts of the staff order endpoints of the Admin API (backend/src/Order/Application: StaffOrderQueries.cs and
 * OrderActionContracts.cs; described in docs/architecture/05-api-contract.md, "Staff order reads").
 */

/** `OrderStatus` of the server. It is sent as a number, also in the `status` filter. */
export const OrderStatus = {
  Pending: 1,
  Confirmed: 2,
  Processing: 3,
  ReadyForDelivery: 4,
  OutForDelivery: 5,
  Delivered: 6,
  Cancelled: 7,
} as const;
export type KnownOrderStatus = (typeof OrderStatus)[keyof typeof OrderStatus];
/** Typed as an open number as well, so a status added later is shown as unknown instead of breaking the page. */
export type OrderStatusCode = KnownOrderStatus | (number & {});

/** Every status, in the order of the life cycle. */
export const orderStatuses: readonly KnownOrderStatus[] = Object.values(OrderStatus);

/** Whose orders: every shop (ADMIN), or one shop the signed-in owner owns (POOJA_SHOP). The server checks it on every call. */
export type OrderScope = { kind: "admin" } | { kind: "shop"; shopId: string };

/** A row of `GET {scope}/orders`. The server sends no customer data in it. */
export interface OrderListItem {
  id: string;
  orderNumber: string;
  shopId: string;
  shopName: string;
  status: OrderStatusCode;
  total: number;
  currency: string;
  /** Number of order lines (different products), not of units. */
  itemCount: number;
  createdAtUtc: string;
  /** Only for a pending order; null for orders from before stock was reserved. */
  confirmBeforeUtc: string | null;
}

/** The filters that the list and the summary share. `from` is inclusive, `to` exclusive; both carry an offset. */
export interface OrderFilter {
  search?: string;
  from?: string;
  to?: string;
  /** Administrators only. */
  shopId?: string;
}

export interface OrderListQuery extends OrderFilter {
  status?: KnownOrderStatus;
  page: number;
  pageSize: number;
}

export interface OrderSummary {
  totalCount: number;
  /** Every status once, also those without orders. */
  statuses: { status: OrderStatusCode; count: number }[];
}

export interface OrderItem {
  productId: string;
  productName: string;
  sku: string;
  quantity: number;
  unitPrice: number;
  lineTotal: number;
}

export interface OrderHistoryEntry {
  fromStatus: OrderStatusCode | null;
  toStatus: OrderStatusCode;
  actor: string;
  reason: string | null;
  occurredAtUtc: string;
}

/** The recipient and address as stored with the order. Personal data: for the order's own page only. */
export interface OrderDelivery {
  contactName: string;
  contactPhone: string;
  addressLine1: string;
  addressLine2: string | null;
  city: string;
  state: string;
  postalCode: string;
  country: string;
}

/** `GET {scope}/orders/{orderId}`. */
export interface OrderDetail {
  id: string;
  orderNumber: string;
  shopId: string;
  shopName: string;
  status: OrderStatusCode;
  /** Sent back as If-Match with every action. */
  version: string;
  subtotal: number;
  taxAmount: number;
  discountAmount: number;
  deliveryCharge: number;
  total: number;
  currency: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  confirmBeforeUtc: string | null;
  items: OrderItem[];
  history: OrderHistoryEntry[];
  delivery: OrderDelivery | null;
}

/** The staff actions, named as in their routes. */
export type OrderActionName =
  "confirm" | "start-processing" | "ready" | "dispatch" | "deliver" | "cancel";

/** Reasons the server accepts from staff (OrderCancellationRules.Reasons). */
export const cancellationReasons = [
  "customer_request",
  "out_of_stock",
  "address_not_served",
  "suspected_abuse",
  "other",
] as const;
export type CancellationReason = (typeof cancellationReasons)[number];

export interface CancellationInput {
  reason: CancellationReason;
  note: string | null;
}

/** Answer of every action: only what was recorded. A repeated request gets the same answer. */
export interface OrderActionResult {
  orderId: string;
  orderNumber: string;
  shopId: string;
  action: string;
  fromStatus: OrderStatusCode;
  status: OrderStatusCode;
  /** False when the order was in that status already. */
  changed: boolean;
  version: string;
  occurredAtUtc: string;
}
