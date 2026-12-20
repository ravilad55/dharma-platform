/**
 * Where the answer of the checkout is kept for the confirmation screen. Number, date and total never change, so they can be shown even if the
 * order itself cannot be loaded. The status can have changed since (a repeated checkout gets its first answer again) and must come from the order.
 */
export const createdOrderKey = (orderId: string) => ["created-order", orderId] as const;
