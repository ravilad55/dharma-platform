import type { Versioned } from "../types";

/** Contracts of the menu endpoints (backend/src/Dharma.Admin.Api/Controllers/FoodMenuMessages.cs). Every price is in whole paise. */

export type MenuStatus = "draft" | "published";
export type MenuPart = "item" | "variant" | "add_on";

export interface MenuHead {
  status: MenuStatus;
  version: string;
}

export interface MenuCategory extends Versioned {
  name: string;
  description: string | null;
  isActive: boolean;
}

/** One size of a dish. */
export interface MenuVariant {
  id: string;
  name: string;
  priceMinor: number;
  isSoldOut: boolean;
}

export interface MenuAddOn extends MenuVariant {
  dietaryMark: "vegetarian";
}

export interface MenuAddOnGroup {
  id: string;
  name: string;
  minChoices: number;
  maxChoices: number;
  /** False when too many add-ons are sold out for what the group demands. */
  canBeSatisfied: boolean;
  addOns: MenuAddOn[];
}

export interface MenuItem extends Versioned {
  categoryId: string;
  name: string;
  description: string | null;
  dietaryMark: "vegetarian";
  /** When the partner last confirmed it. Dharma does not certify it. */
  vegetarianConfirmedAt: string;
  isActive: boolean;
  isSoldOut: boolean;
  /** As far as the dish itself is concerned. */
  isOrderable: boolean;
  /** Null for a dish with sizes. */
  priceMinor: number | null;
  variants: MenuVariant[];
  addOnGroups: MenuAddOnGroup[];
  imageUrl: string | null;
  /** Of what is sold out; `version` is that of everything else. */
  availabilityVersion: string;
}

export interface FoodMenu extends MenuHead {
  outletId: string;
  categories: MenuCategory[];
  /** By category, then in their order. */
  items: MenuItem[];
}

export interface MenuCategoryInput {
  name: string;
  description: string | null;
  isActive: boolean;
}

export interface MenuPriceInput {
  /** Missing for a new one. */
  id?: string;
  name: string;
  priceMinor: number;
}

export interface MenuItemInput {
  categoryId: string;
  name: string;
  description: string | null;
  isActive: boolean;
  dietaryMark: "vegetarian";
  vegetarianConfirmed: boolean;
  /** Either this or sizes. */
  priceMinor: number | null;
  variants: MenuPriceInput[];
  addOnGroups: {
    id?: string;
    name: string;
    minChoices: number;
    maxChoices: number;
    addOns: MenuPriceInput[];
  }[];
}
