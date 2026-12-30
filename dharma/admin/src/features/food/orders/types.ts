/** Food orders as the API sends them (doc 38). Codes stay codes; `labels.ts` has the texts. */
export type FoodOrderStatus =
  | "placed"
  | "accepted"
  | "preparing"
  | "ready_for_pickup"
  | "ready_for_dispatch"
  | "dispatched"
  | "completed"
  | "rejected"
  | "expired"
  | "cancelled";

export type FoodOrderStep =
  | "accept"
  | "reject"
  | "start_preparing"
  | "ready_for_pickup"
  | "ready_for_dispatch"
  | "dispatch"
  | "complete"
  | "cancel";

export type FoodFulfilment = "delivery" | "takeaway";
export type FoodPaymentMethod = "cod" | "online";
export type FoodPaymentStatus =
  "pending" | "initiated" | "succeeded" | "failed" | "cancelled" | "refund_pending" | "refunded";

export interface FoodOrderSummary {
  id: string;
  reference: string;
  businessId: string;
  outletId: string;
  outletName: string;
  status: FoodOrderStatus;
  fulfilment: FoodFulfilment;
  receivedAt: string;
  /** Null once somebody has answered. */
  acceptBefore: string | null;
  endedAt: string | null;
  /** Everything below is null for kitchen staff, except the number of items. */
  endReason: string | null;
  itemCount: number;
  customerName: string | null;
  paymentMethod: FoodPaymentMethod | null;
  paymentStatus: FoodPaymentStatus | null;
  paymentInReview: boolean | null;
  totalMinor: number | null;
}

export interface FoodOrderPage {
  items: FoodOrderSummary[];
  /** Orders in each state for the same filters, whatever state is chosen. */
  counts: Partial<Record<FoodOrderStatus, number>>;
  page: number;
  pageSize: number;
  totalCount: number;
  /** The clock of the server. */
  asOf: string;
}

export interface FoodOrderLine {
  name: string;
  sizeName: string | null;
  quantity: number;
  addOns: { name: string; groupName: string }[];
  /** Null for kitchen staff and on the kitchen board. */
  unitPriceMinor: number | null;
  lineTotalMinor: number | null;
}

export interface FoodOrderAddress {
  line1: string;
  line2: string | null;
  city: string;
  state: string;
  postalCode: string;
  country: string;
}

export interface FoodOrderPayment {
  method: FoodPaymentMethod;
  status: FoodPaymentStatus;
  inReview: boolean;
  itemsMinor: number;
  deliveryFeeMinor: number;
  taxes: { mode: string; addedMinor: number };
  totalMinor: number;
}

export interface FoodOrderEvent {
  status: FoodOrderStatus | "pending_payment";
  at: string;
  actor: "customer" | "partner" | "system";
  /** For administrators only. */
  actorUserId: string | null;
  reason: string | null;
  note: string | null;
}

export interface FoodOrder {
  id: string;
  reference: string;
  businessId: string;
  outletId: string;
  outletName: string;
  status: FoodOrderStatus;
  fulfilment: FoodFulfilment;
  receivedAt: string;
  acceptBefore: string | null;
  endedAt: string | null;
  endReason: string | null;
  items: FoodOrderLine[];
  itemCount: number;
  /** Null for kitchen staff, and for everybody 24 hours after the end. */
  customer: { name: string | null; phone: string; address: FoodOrderAddress | null } | null;
  /** Null for kitchen staff. */
  payment: FoodOrderPayment | null;
  collectionInstructions: string | null;
  events: FoodOrderEvent[];
  /** What the caller may do now. The server checks it again. */
  steps: FoodOrderStep[];
  asOf: string;
  version: string;
}

export interface KitchenOrder {
  id: string;
  reference: string;
  status: FoodOrderStatus;
  fulfilment: FoodFulfilment;
  receivedAt: string;
  acceptBefore: string | null;
  items: FoodOrderLine[];
  itemCount: number;
  steps: FoodOrderStep[];
  version: string;
}

export interface KitchenBoard {
  outletId: string;
  outletName: string;
  orders: KitchenOrder[];
  isComplete: boolean;
  asOf: string;
}

export interface FoodOrderStepInput {
  reason?: string;
  note?: string;
}

/** What identifies an order for a step. */
export interface FoodOrderRef {
  id: string;
  outletId: string;
  version: string;
}

export interface FoodOrderListQuery {
  outletId?: string;
  /** Codes, separated by commas. */
  status?: string;
  fulfilment?: string;
  paymentMethod?: string;
  reference?: string;
  from?: string;
  to?: string;
  page: number;
  pageSize: number;
}

/** Members see the orders of one business, administrators those of all or of one. */
export type FoodOrderScope =
  { kind: "partner"; businessId: string } | { kind: "admin"; businessId?: string };
