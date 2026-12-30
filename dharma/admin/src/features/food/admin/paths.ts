export const businessesPath = "/food/businesses";

export function businessPath(businessId: string): string {
  return `${businessesPath}/${encodeURIComponent(businessId)}`;
}

export function outletPath(businessId: string, outletId: string): string {
  return `${businessPath(businessId)}/outlets/${encodeURIComponent(outletId)}`;
}

export function menuPath(businessId: string, outletId: string): string {
  return `${outletPath(businessId, outletId)}/menu`;
}

export const foodOrdersPath = "/food/orders";

export function foodOrderPath(orderId: string): string {
  return `${foodOrdersPath}/${encodeURIComponent(orderId)}`;
}
