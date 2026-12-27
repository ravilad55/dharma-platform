import { outletId } from "../testData";
import type { FoodMenu, MenuCategory, MenuItem } from "./types";

/** Invented data. */
export const starters: MenuCategory = {
  id: "cat-1",
  name: "Starters",
  description: null,
  isActive: true,
  version: "c1-1",
};
export const mains: MenuCategory = { ...starters, id: "cat-2", name: "Mains", version: "c1-2" };

export const dish = (over: Partial<MenuItem> = {}): MenuItem => ({
  id: "dish-1",
  categoryId: starters.id,
  name: "Paneer Tikka",
  description: null,
  dietaryMark: "vegetarian",
  vegetarianConfirmedAt: "2026-12-20T08:00:00Z",
  isActive: true,
  isSoldOut: false,
  isOrderable: true,
  priceMinor: 24050,
  variants: [],
  addOnGroups: [],
  imageUrl: null,
  version: "i1-1",
  availabilityVersion: "s1-1",
  ...over,
});

export const sized = (over: Partial<MenuItem> = {}): MenuItem =>
  dish({
    id: "dish-2",
    name: "Veg Biryani",
    priceMinor: null,
    variants: [
      { id: "size-1", name: "Half", priceMinor: 15000, isSoldOut: false },
      { id: "size-2", name: "Full", priceMinor: 25000, isSoldOut: true },
    ],
    addOnGroups: [
      {
        id: "group-1",
        name: "Dips",
        minChoices: 0,
        maxChoices: 2,
        canBeSatisfied: true,
        addOns: [
          {
            id: "add-1",
            name: "Raita",
            priceMinor: 0,
            dietaryMark: "vegetarian",
            isSoldOut: false,
          },
          {
            id: "add-2",
            name: "Salan",
            priceMinor: 2000,
            dietaryMark: "vegetarian",
            isSoldOut: false,
          },
        ],
      },
    ],
    version: "i1-5",
    availabilityVersion: "s1-7",
    ...over,
  });

export const menu = (over: Partial<FoodMenu> = {}): FoodMenu => ({
  outletId,
  status: "draft",
  categories: [starters, mains],
  items: [dish(), sized()],
  version: "n1-3",
  ...over,
});
