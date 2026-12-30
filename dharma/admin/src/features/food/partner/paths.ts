export function ownOutletsPath(businessId: string): string {
  return `/partner/food/outlets?business=${encodeURIComponent(businessId)}`;
}

export function ownOutletPath(outletId: string): string {
  return `/partner/food/outlets/${encodeURIComponent(outletId)}`;
}

export function ownMenuPath(outletId: string): string {
  return `${ownOutletPath(outletId)}/menu`;
}

export const ownOrdersPath = "/partner/food/orders";

export function ownOrderPath(outletId: string, orderId: string): string {
  return `${ownOrdersPath}/${encodeURIComponent(outletId)}/${encodeURIComponent(orderId)}`;
}

export function kitchenPath(businessId: string): string {
  return `/partner/food/kitchen?business=${encodeURIComponent(businessId)}`;
}
