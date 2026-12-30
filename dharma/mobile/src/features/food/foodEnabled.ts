/**
 * FOOD_MARKETPLACE_ENABLED. Expo gives the app only settings with the prefix EXPO_PUBLIC_, and only if the name is written out like this.
 * The value is fixed when the app is built: .env.development and .env.test say true, .env.production says false.
 * Only the exact text "true" counts. It hides food from customers and protects nothing: the API is public.
 * True in Production needs the approval of the product owner (docs/architecture/31-food-catalogue.md, section 7).
 */
export const isFoodEnabled = (): boolean => process.env.EXPO_PUBLIC_FOOD_MARKETPLACE_ENABLED === "true";
