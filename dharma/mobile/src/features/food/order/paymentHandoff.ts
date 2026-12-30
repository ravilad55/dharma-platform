import type { FoodPaymentStart } from "../../../api/foodOrders";

/**
 * Opens the checkout of one payment provider and returns when the customer is back, however it ended. What the provider's component says about the
 * result is not even passed on: only the server knows whether an order is paid (docs/architecture/35-food-payments.md).
 */
export type PaymentHandoff = (start: FoodPaymentStart) => Promise<void>;

/** Empty until the product owner has chosen a provider. Its component is then added here, under the name that the server uses. */
export const paymentHandoffs: Record<string, PaymentHandoff> = {};

/** Without a component the app offers no online payment, even if a server would take it: the cart would be emptied for an order that nobody can pay here. */
export const canPayOnline = () => Object.keys(paymentHandoffs).length > 0;
