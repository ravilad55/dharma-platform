import { z } from "zod";

import { emptyToNull } from "../rules";
import { maxPriceMinor, parseRupees, toRupeesText } from "./money";
import type { FoodMenu, MenuItem, MenuItemInput, MenuPriceInput } from "./types";

/** Client-side copies of the server's rules (MenuRules and MenuLimits). The server is authoritative. */
export const menuLimits = {
  categories: 50,
  items: 500,
  variants: 10,
  groups: 10,
  addOns: 30,
} as const;

const name = (label: string, max: number) =>
  z.string().trim().min(1, `${label} is required.`).max(max, `Use ${max} characters or fewer.`);

const price = (mayBeFree: boolean) =>
  z.string().superRefine((text, context) => {
    const minor = parseRupees(text);
    const message =
      text.trim() === ""
        ? "Enter a price."
        : minor === null
          ? "Enter an amount in rupees, for example 240 or 240.50."
          : minor > maxPriceMinor
            ? "A price can be at most ₹1,00,000."
            : minor === 0 && !mayBeFree
              ? "The price must be more than zero."
              : null;
    if (message) context.addIssue({ code: "custom", message });
  });

function refuseRepeatedNames(
  entries: { name: string }[],
  what: string,
  path: (string | number)[],
  context: z.RefinementCtx,
) {
  const seen = new Set<string>();
  entries.forEach((entry, index) => {
    const key = entry.name.trim().toLocaleLowerCase();
    if (key && seen.has(key)) {
      context.addIssue({
        code: "custom",
        path: [...path, index, "name"],
        message: `Another ${what} has this name.`,
      });
    }
    seen.add(key);
  });
}

export const categorySchema = z.object({
  name: name("Name", 100),
  description: z.string().trim().max(300, "Use 300 characters or fewer."),
  isActive: z.boolean(),
});
export type CategoryValues = z.infer<typeof categorySchema>;

const count = z.string().regex(/^\d{1,2}$/, "Enter a whole number.");

const groupSchema = z
  .object({
    /** Of the server; empty for a new one. `id` belongs to react-hook-form. */
    key: z.string(),
    name: name("Name", 100),
    minChoices: count,
    maxChoices: count,
    addOns: z
      .array(z.object({ key: z.string(), name: name("Name", 100), price: price(true) }))
      .min(1, "Add at least one add-on.")
      .max(menuLimits.addOns, `Use at most ${menuLimits.addOns} add-ons.`),
  })
  .superRefine((group, context) => {
    const [min, max] = [Number(group.minChoices), Number(group.maxChoices)];
    const refuse = (field: string, message: string) =>
      context.addIssue({ code: "custom", path: [field], message });
    if (max < 1) refuse("maxChoices", "At least 1.");
    else if (max > group.addOns.length) refuse("maxChoices", "Not more than there are add-ons.");
    if (min > max) refuse("minChoices", "Not more than the most choices.");
    refuseRepeatedNames(group.addOns, "add-on", ["addOns"], context);
  });

export const itemSchema = z
  .object({
    categoryId: z.string().min(1, "Choose a category."),
    name: name("Name", 150),
    description: z.string().trim().max(500, "Use 500 characters or fewer."),
    isActive: z.boolean(),
    pricing: z.enum(["single", "sizes"]),
    price: z.string(),
    variants: z.array(z.object({ key: z.string(), name: z.string(), price: z.string() })),
    addOnGroups: z.array(groupSchema).max(menuLimits.groups),
    vegetarianConfirmed: z.boolean().refine((confirmed) => confirmed, {
      message: "Confirm this to save the dish.",
    }),
  })
  .superRefine((item, context) => {
    // Only the chosen kind of price is checked; what was typed for the other one is not sent.
    const check = (schema: z.ZodType, value: unknown, path: (string | number)[]) => {
      for (const issue of schema.safeParse(value).error?.issues ?? []) {
        context.addIssue({
          code: "custom",
          path: [...path, ...(issue.path as (string | number)[])],
          message: issue.message,
        });
      }
    };
    if (item.pricing === "single") check(price(false), item.price, ["price"]);
    else {
      const sizes = z
        .array(z.object({ name: name("Name", 50), price: price(false) }))
        .min(1, "Add at least one size.")
        .max(menuLimits.variants);
      check(sizes, item.variants, ["variants"]);
      refuseRepeatedNames(item.variants, "size", ["variants"], context);
    }
    refuseRepeatedNames(item.addOnGroups, "group", ["addOnGroups"], context);
  });
export type ItemValues = z.infer<typeof itemSchema>;

/** The confirmation is never filled in: it is given for each version of a dish. */
export function toItemValues(item: MenuItem | undefined, categoryId: string): ItemValues {
  const toRow = (entry: { id: string; name: string; priceMinor: number }) => ({
    key: entry.id,
    name: entry.name,
    price: toRupeesText(entry.priceMinor),
  });
  return {
    categoryId: item?.categoryId ?? categoryId,
    name: item?.name ?? "",
    description: item?.description ?? "",
    isActive: item?.isActive ?? true,
    pricing: item?.variants.length ? "sizes" : "single",
    price: item?.priceMinor ? toRupeesText(item.priceMinor) : "",
    variants: item?.variants.map(toRow) ?? [],
    addOnGroups:
      item?.addOnGroups.map((group) => ({
        key: group.id,
        name: group.name,
        minChoices: String(group.minChoices),
        maxChoices: String(group.maxChoices),
        addOns: group.addOns.map(toRow),
      })) ?? [],
    vegetarianConfirmed: false,
  };
}

/** Only for values that passed {@link itemSchema}. */
export function toItemInput(values: ItemValues): MenuItemInput {
  const known = (key: string) => (key ? { id: key } : {});
  const toPrice = (row: { key: string; name: string; price: string }): MenuPriceInput => ({
    ...known(row.key),
    name: row.name.trim(),
    priceMinor: parseRupees(row.price)!,
  });
  const single = values.pricing === "single";
  return {
    categoryId: values.categoryId,
    name: values.name,
    description: emptyToNull(values.description),
    isActive: values.isActive,
    dietaryMark: "vegetarian",
    vegetarianConfirmed: values.vegetarianConfirmed,
    priceMinor: single ? parseRupees(values.price) : null,
    variants: single ? [] : values.variants.map(toPrice),
    addOnGroups: values.addOnGroups.map((group) => ({
      ...known(group.key),
      name: group.name,
      minChoices: Number(group.minChoices),
      maxChoices: Number(group.maxChoices),
      addOns: group.addOns.map(toPrice),
    })),
  };
}

/** "addOnGroups[0].addOns[1].name" of the server is "addOnGroups.0.addOns.1.name" in the form. */
export function toFormPath(field: string): string {
  return field.replace(/\[(\d+)\]/g, ".$1").replace(/\.priceMinor$/, ".price");
}

/** Why customers could not order a dish of an active category now, or null. */
export function obstacleOf(item: MenuItem): string | null {
  if (item.isOrderable) return null;
  if (!item.isActive) return "Inactive";
  if (item.isSoldOut) return "Sold out";
  if (item.variants.length > 0 && item.variants.every((variant) => variant.isSoldOut)) {
    return "All sizes sold out";
  }
  const group = item.addOnGroups.find(({ canBeSatisfied }) => !canBeSatisfied);
  return group ? `Not enough choices left in “${group.name}”` : "Cannot be ordered";
}

/** Whether publishing can succeed: an active dish in an active category. */
export function hasDishToPublish(menu: FoodMenu): boolean {
  const active = new Set(menu.categories.filter(({ isActive }) => isActive).map(({ id }) => id));
  return menu.items.some((item) => item.isActive && active.has(item.categoryId));
}
