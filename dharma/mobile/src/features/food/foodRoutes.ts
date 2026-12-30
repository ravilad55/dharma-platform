// Only ids are passed on. The PIN code never becomes part of an address: a browser would keep it in its history.
export const outletRoute = (outletId: string) => ({ pathname: "/(protected)/food/[outletId]" as const, params: { outletId } });
export const dishRoute = (outletId: string, itemId: string) => ({ pathname: "/(protected)/food/[outletId]/items/[itemId]" as const, params: { outletId, itemId } });
export const foodCartRoute = "/(protected)/food/cart" as const;
export const foodCheckoutRoute = "/(protected)/food/checkout" as const;
export const foodOrdersRoute = "/(protected)/food/orders" as const;
export const foodOrderRoute = (orderId: string) => ({ pathname: "/(protected)/food/orders/[orderId]" as const, params: { orderId } });
export const foodPaymentRoute = (orderId: string) => ({ pathname: "/(protected)/food/orders/[orderId]/payment" as const, params: { orderId } });
export const foodConfirmationRoute = (orderId: string) => ({ pathname: "/(protected)/food/orders/[orderId]/confirmation" as const, params: { orderId } });
export const paramText = (value: string | string[] | undefined) => (Array.isArray(value) ? value[0] : value) ?? "";
