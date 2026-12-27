export function ownOutletsPath(businessId: string): string {
  return `/partner/food/outlets?business=${encodeURIComponent(businessId)}`;
}

export function ownOutletPath(outletId: string): string {
  return `/partner/food/outlets/${encodeURIComponent(outletId)}`;
}

export function ownMenuPath(outletId: string): string {
  return `${ownOutletPath(outletId)}/menu`;
}
