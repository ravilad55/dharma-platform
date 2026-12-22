import {
  type KnownOrderStatus,
  type OrderActionResult,
  type OrderDetail,
  type OrderListItem,
  orderStatuses,
  type OrderSummary,
} from "./types";

export const shopId = "11111111-1111-4111-8111-111111111111";
export const otherShopId = "22222222-2222-4222-8222-222222222222";

export function orderRow(overrides: Partial<OrderListItem> = {}): OrderListItem {
  return {
    id: "order-1",
    orderNumber: "DRM-0001",
    shopId,
    shopName: "Lakshmi Stores",
    status: 2,
    total: 1234.5,
    currency: "INR",
    itemCount: 2,
    createdAtUtc: "2026-12-20T06:30:00Z",
    confirmBeforeUtc: null,
    ...overrides,
  };
}

export function orderDetail(overrides: Partial<OrderDetail> = {}): OrderDetail {
  return {
    id: "order-1",
    orderNumber: "DRM-0001",
    shopId,
    shopName: "Lakshmi Stores",
    status: 1,
    version: "o1",
    subtotal: 1000,
    taxAmount: 180,
    discountAmount: 50,
    deliveryCharge: 40,
    total: 1170,
    currency: "INR",
    createdAtUtc: "2026-12-20T06:30:00Z",
    updatedAtUtc: "2026-12-20T06:31:00Z",
    confirmBeforeUtc: "2099-01-01T00:00:00Z",
    items: [
      {
        productId: "prod-1",
        productName: "Brass diya",
        sku: "DIYA-1",
        quantity: 4,
        unitPrice: 250,
        lineTotal: 1000,
      },
    ],
    history: [
      {
        fromStatus: null,
        toStatus: 1,
        actor: "customer",
        reason: "Order created.",
        occurredAtUtc: "2026-12-20T06:30:00Z",
      },
    ],
    delivery: {
      contactName: "Meera Example",
      contactPhone: "+910000000001",
      addressLine1: "1 Test Street",
      addressLine2: "Second floor",
      city: "Hyderabad",
      state: "Telangana",
      postalCode: "500001",
      country: "India",
    },
    ...overrides,
  };
}

/** Counts per status; statuses that are not given have none. */
export function orderSummary(counts: Partial<Record<KnownOrderStatus, number>> = {}): OrderSummary {
  const statuses = orderStatuses.map((status) => ({ status, count: counts[status] ?? 0 }));
  return { totalCount: statuses.reduce((sum, entry) => sum + entry.count, 0), statuses };
}

export function actionResult(overrides: Partial<OrderActionResult> = {}): OrderActionResult {
  return {
    orderId: "order-1",
    orderNumber: "DRM-0001",
    shopId,
    action: "confirm",
    fromStatus: 1,
    status: 2,
    changed: true,
    version: "o2",
    occurredAtUtc: "2026-12-20T07:00:00Z",
    ...overrides,
  };
}
