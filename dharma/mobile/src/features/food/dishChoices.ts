import type { FoodAddOnGroup, FoodDishDetails } from "../../api/food";

/** What the customer has marked on the page of a dish, to see the price. It is never stored or sent. */
export type DishChoices = { sizeId: string | null; addOns: Record<string, string[]> };
export const noChoices: DishChoices = { sizeId: null, addOns: {} };

/** Without what has been sold out or has disappeared since it was marked. */
export function currentChoices({ dish, addOnGroups }: FoodDishDetails, choices: DishChoices): DishChoices {
  return {
    sizeId: dish.sizes.some((size) => size.id === choices.sizeId && !size.isSoldOut) ? choices.sizeId : null,
    addOns: Object.fromEntries(addOnGroups.map((group) => [group.id, (choices.addOns[group.id] ?? []).filter((id) => group.addOns.some((addOn) => addOn.id === id && !addOn.isSoldOut)).slice(0, group.maxChoices)])),
  };
}

/** Marks or unmarks an add-on. In a group with one choice the new one replaces the old one; otherwise nothing goes beyond the maximum. */
export function toggleAddOn(group: FoodAddOnGroup, chosen: string[], addOnId: string): string[] {
  if (chosen.includes(addOnId)) return chosen.filter((id) => id !== addOnId);
  if (!group.addOns.some((addOn) => addOn.id === addOnId && !addOn.isSoldOut)) return chosen;
  if (group.maxChoices === 1) return [addOnId];
  return chosen.length < group.maxChoices ? [...chosen, addOnId] : chosen;
}

/** Null until a size is marked, if there are sizes. Whole paise. */
export function previewPrice({ dish, addOnGroups }: FoodDishDetails, choices: DishChoices): number | null {
  const base = dish.sizes.length ? dish.sizes.find((size) => size.id === choices.sizeId)?.priceMinor : dish.priceMinor;
  if (base === null || base === undefined) return null;
  return addOnGroups.reduce((sum, group) => group.addOns.reduce((inner, addOn) => inner + (choices.addOns[group.id]?.includes(addOn.id) ? addOn.priceMinor : 0), sum), base);
}

/** What still has to be chosen, for example "Choose a size" or "Choose 1 more: Bread". */
export function missingChoices({ dish, addOnGroups }: FoodDishDetails, choices: DishChoices): string[] {
  const groups = addOnGroups.flatMap((group) => {
    const missing = group.minChoices - (choices.addOns[group.id]?.length ?? 0);
    return missing > 0 ? [`Choose ${missing} more: ${group.name}`] : [];
  });
  return dish.sizes.length && !choices.sizeId ? ["Choose a size", ...groups] : groups;
}
