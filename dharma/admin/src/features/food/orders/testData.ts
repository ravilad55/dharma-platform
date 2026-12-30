import { businessId, outletId } from "../testData";
import type {
  FoodOrder,
  FoodOrderPage,
  FoodOrderSummary,
  KitchenBoard,
  KitchenOrder,
} from "./types";

/** Invented orders. No real person, address or phone number. */
export const orderId = "77777777-7777-4777-8777-777777777777";
export const otherOrderId = "88888888-8888-4888-8888-888888888888";
export const asOf = "2026-12-30T10:00:00Z";

export const summary = (over: Partial<FoodOrderSummary> = {}): FoodOrderSummary => ({
  id: orderId,
  reference: "FOOD-7K3MQ9XT2B",
  businessId,
  outletId,
  outletName: "Station Road",
  status: "placed",
  fulfilment: "delivery",
  receivedAt: "2026-12-30T09:55:00Z",
  acceptBefore: "2026-12-30T10:05:00Z",
  endedAt: null,
  endReason: null,
  itemCount: 3,
  customerName: "Test Customer",
  paymentMethod: "cod",
  paymentStatus: "pending",
  paymentInReview: false,
  totalMinor: 73550,
  ...over,
});

export const orderPage = (
  items: FoodOrderSummary[],
  over: Partial<FoodOrderPage> = {},
): FoodOrderPage => ({
  items,
  counts: { placed: items.length },
  page: 1,
  pageSize: 20,
  totalCount: items.length,
  asOf,
  ...over,
});

export const foodOrder = (over: Partial<FoodOrder> = {}): FoodOrder => ({
  id: orderId,
  reference: "FOOD-7K3MQ9XT2B",
  businessId,
  outletId,
  outletName: "Station Road",
  status: "placed",
  fulfilment: "delivery",
  receivedAt: "2026-12-30T09:55:00Z",
  acceptBefore: "2026-12-30T10:05:00Z",
  endedAt: null,
  endReason: null,
  items: [
    {
      name: "Thali",
      sizeName: "Full",
      quantity: 2,
      addOns: [
        { name: "Naan", groupName: "Bread" },
        { name: "Curd", groupName: "Extras" },
      ],
      unitPriceMinor: 32005,
      lineTotalMinor: 64010,
    },
    {
      name: "Samosa",
      sizeName: null,
      quantity: 3,
      addOns: [],
      unitPriceMinor: 2000,
      lineTotalMinor: 6000,
    },
  ],
  itemCount: 5,
  customer: {
    name: "Test Customer",
    phone: "+910000000009",
    address: {
      line1: "2 Test Lane",
      line2: null,
      city: "Pune",
      state: "MH",
      postalCode: "411004",
      country: "IN",
    },
  },
  payment: {
    method: "cod",
    status: "pending",
    inReview: false,
    itemsMinor: 70010,
    deliveryFeeMinor: 3500,
    taxes: { mode: "included_in_prices", addedMinor: 0 },
    totalMinor: 73510,
  },
  collectionInstructions: null,
  events: [
    {
      status: "placed",
      at: "2026-12-30T09:55:00Z",
      actor: "customer",
      actorUserId: null,
      reason: null,
      note: null,
    },
  ],
  steps: ["accept", "reject"],
  asOf,
  version: "r1-1",
  ...over,
});

/** The same order for kitchen staff, as the server sends it. */
export const forKitchenStaff = (order: FoodOrder): FoodOrder => ({
  ...order,
  customer: null,
  payment: null,
  endReason: null,
  items: order.items.map((line) => ({ ...line, unitPriceMinor: null, lineTotalMinor: null })),
});

export const kitchenOrder = (over: Partial<KitchenOrder> = {}): KitchenOrder => ({
  id: orderId,
  reference: "FOOD-7K3MQ9XT2B",
  status: "placed",
  fulfilment: "delivery",
  receivedAt: "2026-12-30T09:55:00Z",
  acceptBefore: "2026-12-30T10:05:00Z",
  items: forKitchenStaff(foodOrder()).items,
  itemCount: 5,
  steps: ["accept", "reject"],
  version: "r1-1",
  ...over,
});

export const board = (orders: KitchenOrder[], over: Partial<KitchenBoard> = {}): KitchenBoard => ({
  outletId,
  outletName: "Station Road",
  orders,
  isComplete: true,
  asOf,
  ...over,
});
