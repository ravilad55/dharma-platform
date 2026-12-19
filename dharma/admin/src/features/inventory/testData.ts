import type { PagedResult } from "@/api/types";

import type { InventoryDetail, InventoryItem, InventoryMovement } from "./types";

/** A configured product, as `GET {scope}/inventory/{productId}` returns it. */
export function inventoryItem(overrides: Partial<InventoryItem> = {}): InventoryItem {
  return {
    productId: "prod-1",
    productName: "Clay diya",
    sku: "DIYA-1",
    shopId: "shop-1",
    shopName: "Lakshmi Stores",
    onHand: 62,
    reserved: 5,
    available: 57,
    shortage: 0,
    unit: "pack",
    stockStatus: "in_stock",
    lowStockThreshold: 10,
    trackingMode: "none",
    updatedAtUtc: "2026-12-16T10:15:00.123456+00:00",
    version: "v1-638700000000000000",
    ...overrides,
  };
}

/** A product without opening stock: every quantity, the unit and the version are null. */
export function notConfiguredItem(): InventoryItem {
  return inventoryItem({
    onHand: null,
    reserved: null,
    available: null,
    shortage: null,
    unit: null,
    stockStatus: "not_configured",
    lowStockThreshold: null,
    updatedAtUtc: null,
    version: null,
  });
}

export function detail(item: InventoryItem, etag = item.version ? `"${item.version}"` : null) {
  return { item, etag } satisfies InventoryDetail;
}

export function movement(overrides: Partial<InventoryMovement> = {}): InventoryMovement {
  return {
    id: "mov-1",
    number: 1,
    type: "opening_stock",
    reason: null,
    onHandBefore: 0,
    onHandDelta: 12,
    onHandAfter: 12,
    reservedDelta: 0,
    reservedAfter: 0,
    referenceNumber: null,
    note: null,
    actor: "partner",
    actorName: null,
    occurredAtUtc: "2026-12-15T08:00:00+00:00",
    orderId: null,
    orderNumber: null,
    ...overrides,
  };
}

export function movementPage(
  items: InventoryMovement[],
  page = 1,
  pageSize = 20,
  totalCount = items.length,
): PagedResult<InventoryMovement> {
  return { items, page, pageSize, totalCount };
}
