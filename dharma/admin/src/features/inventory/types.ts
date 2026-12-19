/**
 * Contracts of the inventory read endpoints of the Admin API (doc 28 §10.3 and §19.9;
 * backend/src/PoojaSamagri/Application/InventoryQueries.cs: InventoryItemDto,
 * InventoryMovementHistoryDto, InventoryMovementQuery).
 */

/**
 * Stock status codes the server calculates (doc 28 §3.4). Typed as an open string as well, so a code
 * added later is shown as it is instead of breaking the page.
 */
export type StockStatus =
  "not_configured" | "shortage" | "out_of_stock" | "low_stock" | "in_stock" | (string & {});

export type InventoryUnit = "piece" | "pack" | (string & {});

/** Movement type codes the server accepts in the `type` filter (doc 28 §19.9, doc 28-B §10.4). */
export const knownMovementTypes = [
  "opening_stock",
  "receipt",
  "adjustment",
  "damage",
  "wastage",
  "reserved",
  "released",
  "dispatched",
] as const;
export type KnownMovementType = (typeof knownMovementTypes)[number];

/**
 * The types that only hold or free units of an order. The server leaves them out unless
 * `includeReservations=true`, and refuses them as a filter without it (`400 inventory_query_invalid`).
 */
export const reservationMovementTypes: readonly KnownMovementType[] = ["reserved", "released"];
export type MovementType = KnownMovementType | (string & {});

export type MovementActor = "admin" | "partner" | "customer" | "system" | (string & {});

/**
 * `GET {scope}/inventory/{productId}`. For `not_configured` the unit, every quantity, the threshold,
 * the time and the version are null: the stock is unknown, not 0.
 */
export interface InventoryItem {
  productId: string;
  productName: string;
  sku: string;
  shopId: string;
  shopName: string;
  onHand: number | null;
  reserved: number | null;
  available: number | null;
  /** 0 until the shortage workflow (M4) exists. */
  shortage: number | null;
  unit: InventoryUnit | null;
  stockStatus: StockStatus;
  /** Null when no warning is wanted, and for `not_configured`. */
  lowStockThreshold: number | null;
  /** `none` until batch tracking (step 7). */
  trackingMode: string;
  updatedAtUtc: string | null;
  version: string | null;
}

/**
 * The inventory detail together with the concurrency token for later stock-changing operations
 * (a stock count sends it in If-Match). Null when the product has no opening stock.
 */
export interface InventoryDetail {
  item: InventoryItem;
  etag: string | null;
}

/**
 * One ledger entry, newest first. `actorName` is filled for administrators only, and only for changes by
 * administrators and shop owners: the server never names a customer. A type or actor the server does not know
 * arrives as `unknown`.
 */
export interface InventoryMovement {
  id: string;
  number: number;
  type: MovementType;
  reason: string | null;
  onHandBefore: number;
  onHandDelta: number;
  onHandAfter: number;
  reservedDelta: number;
  reservedAfter: number;
  referenceNumber: string | null;
  note: string | null;
  actor: MovementActor;
  actorName: string | null;
  occurredAtUtc: string;
  /** The order of a reserved, released or dispatched movement; null for every other one. */
  orderId: string | null;
  orderNumber: string | null;
}

/** Filters of the movement history. `from` is inclusive, `to` exclusive; both carry an offset. */
export interface MovementQuery {
  page: number;
  pageSize: number;
  /** Empty for every type. */
  types: KnownMovementType[];
  from?: string;
  to?: string;
  /** Also reserved and released units. Absent or false: the server leaves them out. Dispatches always come. */
  includeReservations?: boolean;
}

/**
 * The stock-changing operations of the portal, named as in their routes: opening stock and receipts (Part 5.2),
 * adjustments and write-offs (Part 5.3), the physical stock count (Part 5.4). They change the same balance, so
 * they share one lock per product.
 */
export const stockOperations = [
  "opening-stock",
  "receipts",
  "adjustments",
  "write-offs",
  "stock-count",
] as const;
export type StockOperation = (typeof stockOperations)[number];

/** Body of `POST {scope}/inventory/{productId}/opening-stock` (doc 28 §10.3, §19.4). Quantities are JSON numbers. */
export interface OpeningStockRequest {
  unit: "piece" | "pack";
  quantity: number;
  lowStockThreshold: number | null;
  note: string | null;
}

/** Body of `POST {scope}/inventory/{productId}/receipts` (doc 28 §10.3, §19.5). */
export interface ReceiptRequest {
  quantity: number;
  referenceNumber: string | null;
  note: string | null;
}

/** Reasons a person may choose for an adjustment, by direction (doc 28 §6.2, §19.6; InventoryReasons). */
export const increaseReasons = ["found", "entry_error", "other"] as const;
export const decreaseReasons = ["lost", "returned_to_supplier", "entry_error", "other"] as const;
export type AdjustmentReason = (typeof increaseReasons)[number] | (typeof decreaseReasons)[number];

/** Body of `POST {scope}/inventory/{productId}/adjustments` (doc 28 §10.3, §19.6). Above 0 adds, below 0 removes. */
export interface AdjustmentRequest {
  quantityChange: number;
  reason: AdjustmentReason;
  note: string | null;
}

/** The movement type of a write-off (doc 28 §19.7): damage and wastage stay apart in the ledger. */
export const writeOffTypes = ["damage", "wastage"] as const;
export type WriteOffType = (typeof writeOffTypes)[number];

/** Reasons a person may choose for a write-off, by type (doc 28 §6.2, §19.7). Expiry belongs to batches (step 7). */
export const writeOffReasons = {
  damage: ["damaged", "broken", "contaminated"],
  wastage: ["wilted", "spoiled", "unsold_discarded"],
} as const satisfies Record<WriteOffType, readonly string[]>;
export type WriteOffReason = (typeof writeOffReasons)[WriteOffType][number];

/** Body of `POST {scope}/inventory/{productId}/write-offs` (doc 28 §10.3, §19.7). `quantity` is the number removed. */
export interface WriteOffRequest {
  type: WriteOffType;
  quantity: number;
  reason: WriteOffReason;
  note: string | null;
}

/**
 * Body of `POST {scope}/inventory/{productId}/stock-count` (doc 28 §10.3, §19.8): the quantity physically counted.
 * The expected quantity is never sent: the server takes it from its own record, under the version in If-Match.
 */
export interface StockCountRequest {
  countedQuantity: number;
  note: string | null;
}

export interface StockOperationPayloads {
  "opening-stock": OpeningStockRequest;
  receipts: ReceiptRequest;
  adjustments: AdjustmentRequest;
  "write-offs": WriteOffRequest;
  "stock-count": StockCountRequest;
}

export type StockOperationPayload<T extends StockOperation> = StockOperationPayloads[T];

/** One movement as a stock change returns it (InventoryMovementDto): no actor name, no time. */
export interface RecordedMovement {
  id: string;
  number: number;
  type: MovementType;
  reason: string | null;
  onHandBefore: number;
  onHandDelta: number;
  onHandAfter: number;
  reservedDelta: number;
  reservedAfter: number;
  referenceNumber: string | null;
  note: string | null;
  actor: MovementActor;
}

/** The count record a stock count returns (StockCountRecordDto). Kept even when nothing differed. */
export interface StockCountRecord {
  id: string;
  expectedQuantity: number;
  countedQuantity: number;
  difference: number;
  note: string | null;
}

/**
 * Answer of every operation (OpeningStockDto, StockChangeDto, StockCountDto): only recorded facts. A repeated request gets
 * the same answer. Unit, status and names are not part of it; the detail is read again for those.
 */
export interface StockChangeResult {
  productId: string;
  shopId: string;
  onHand: number;
  reserved: number;
  available: number;
  /** Opening stock only. */
  lowStockThreshold?: number | null;
  updatedAtUtc: string;
  version: string;
  /** Empty for a count without a difference: it changes no stock, so it writes no movement. */
  movements: RecordedMovement[];
  /** Stock count only. */
  count?: StockCountRecord;
}
