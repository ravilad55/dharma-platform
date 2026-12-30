import { getErrorCode, getErrorStatus } from "../../api/errors";
import type { FoodCart, FoodCartConflict, FoodCartLine } from "../../api/foodCart";
import { formatMinor } from "../../utils/money";

export const itemsText = (count: number) => `${count} ${count === 1 ? "item" : "items"}`;

/** Why a dish in the cart cannot be ordered. An unknown reason claims nothing. */
const lineProblems: Record<string, string> = {
  dish_unavailable: "Not on the menu any more. Please remove it.",
  dish_sold_out: "Sold out at the moment",
  size_unavailable: "This size is not available any more. Please remove it.",
  size_sold_out: "This size is sold out at the moment",
  add_on_unavailable: "An add-on is not available any more. Please remove the dish.",
  add_on_sold_out: "An add-on is sold out at the moment",
  choices_invalid: "The choices for this dish have changed. Please remove it and choose again.",
};
export const lineProblemText = (problem: string) => lineProblems[problem] ?? "Cannot be ordered at the moment";

export const choicesText = (line: { sizeName: string | null; addOns: { name: string }[] }) => [line.sizeName, ...line.addOns.map((addOn) => addOn.name)].filter(Boolean).join(" · ");

export const priceChangeText = (line: Pick<FoodCartLine, "previousUnitPriceMinor" | "unitPriceMinor">, currency: string) =>
  line.previousUnitPriceMinor === null || line.unitPriceMinor === null ? null : `Price changed from ${formatMinor(line.previousUnitPriceMinor, currency)} to ${formatMinor(line.unitPriceMinor, currency)}`;

/** What stands against the whole cart. Null if nothing does. */
export function outletProblemText({ outlet }: FoodCart): string | null {
  if (!outlet) return null;
  if (!outlet.isListed) return `${outlet.name} is not available any more.`;
  const states = [outlet.takeaway, outlet.delivery];
  if (states.some((state) => state === "available" || state === "pin_required")) return null;
  return states.includes("closed") ? `${outlet.name} is closed at the moment.` : `${outlet.name} takes no orders at the moment.`;
}

const refusals: Record<string, string> = {
  dish_unavailable: "This dish is not on the menu any more.",
  dish_sold_out: "This dish is sold out.",
  size_required: "Please choose a size.",
  size_unavailable: "This size is not available any more. Please choose again.",
  size_sold_out: "This size is sold out. Please choose another one.",
  add_on_unavailable: "An add-on is not available any more. Please choose again.",
  add_on_sold_out: "An add-on is sold out. Please choose again.",
  choices_invalid: "Please check your choices for this dish.",
  outlet_not_found: "This restaurant or kitchen is not available any more.",
  outlet_not_orderable: "This restaurant serves guests on site only.",
  outlet_closed: "This restaurant or kitchen is closed at the moment.",
  outlet_not_taking_orders: "This restaurant or kitchen takes no orders at the moment.",
  food_cart_quantity_invalid: "Please choose a quantity from 1 to 99.",
  food_cart_limit_reached: "Your food cart cannot hold more of this.",
  food_cart_item_not_found: "This dish is no longer in your food cart.",
  food_cart_expired: "Your food cart has expired.",
  food_cart_busy: "Your food cart was just changed. Please try again.",
};

/** Whether the change may have been saved although no answer says so. */
export const isUnconfirmed = (error: unknown) => (getErrorStatus(error) ?? 500) >= 500;

/** Never the text of the error itself. */
export const refusalText = (error: unknown) =>
  isUnconfirmed(error) ? "We could not confirm the change. Please check your food cart before you try again." : refusals[getErrorCode(error) ?? ""] ?? "The food cart could not be changed. Please try again.";

export function conflictText({ itemCount, outletName, isExpired }: FoodCartConflict) {
  const items = `${itemsText(itemCount)} from ${outletName}`;
  return isExpired
    ? { title: "Your food cart has expired", message: `It had ${items}. Start a new cart with this dish?`, confirm: "Start New Cart", cancel: "Not Now" }
    : { title: "Replace your food cart?", message: `Your food cart has ${items}. A cart can only have dishes of one place. If you add this dish, the others are removed.`, confirm: "Replace Cart", cancel: "Keep My Cart" };
}
