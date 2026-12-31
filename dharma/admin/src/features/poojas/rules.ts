import { z } from "zod";

import { getErrorCode, getFieldErrors } from "@/api/errors";
import { parseRupees, toRupeesText } from "@/features/food/menu/money";
import { emptyToNull, isOutcomeUnknown } from "@/features/food/rules";
import { parseLanguages } from "@/features/pandits/rules";

import { statusLabels } from "./labels";
import type {
  LinkedProduct,
  PoojaCategoryInput,
  PoojaContentInput,
  PoojaQuery,
  PoojaRevision,
  PoojaStatus,
} from "./types";

/** Client-side copies of the server's limits (PoojaLimits). The server checks everything again. */
export const limits = {
  charges: 20,
  samagri: 100,
  maxAmountMinor: 100_000_000,
  search: 100,
};

/** No answer arrived, or the server does not know whether the change was saved. */
export function isPoojaOutcomeUnknown(error: unknown): boolean {
  return isOutcomeUnknown(error) || getErrorCode(error) === "pooja_outcome_unknown";
}

const text = (label: string, max: number) =>
  z.string().trim().min(1, `${label} is required.`).max(max, `Use ${max} characters or fewer.`);
const optional = (max: number) => z.string().trim().max(max, `Use ${max} characters or fewer.`);
const whole = (min: number, max: number, message: string) =>
  z
    .string()
    .trim()
    .refine(
      (value) => /^\d{1,6}$/.test(value) && Number(value) >= min && Number(value) <= max,
      message,
    );
const amount = z.string().refine((value) => {
  const minor = parseRupees(value);
  return minor !== null && minor >= 1 && minor <= limits.maxAmountMinor;
}, "Enter an amount in ₹ from 0.01 to 10,00,000, for example 2,500 or 2,500.50.");
const supplier = z.enum(["customer", "dharma", "pandit"], { error: "Choose one." });
const displayOrder = whole(0, 10_000, "Enter a whole number from 0 to 10000.");

export const categorySchema = z.object({
  name: text("Name", 200),
  description: optional(1000),
  displayOrder,
});
export type CategoryValues = z.infer<typeof categorySchema>;
export const categoryFields = [
  "name",
  "description",
  "displayOrder",
] as const satisfies readonly (keyof CategoryValues)[];
export const toCategoryInput = (values: CategoryValues): PoojaCategoryInput => ({
  name: values.name,
  description: emptyToNull(values.description),
  displayOrder: Number(values.displayOrder),
});

const chargeSchema = z.object({
  name: text("Name", 200),
  description: text("Description", 1000),
  amount,
});

const samagriSchema = z
  .object({
    name: text("Name", 200),
    description: optional(1000),
    quantity: z
      .string()
      .trim()
      .refine(
        (value) =>
          value === "" ||
          (/^\d{1,6}(\.\d{1,3})?$/.test(value) && Number(value) > 0 && Number(value) <= 100_000),
        "Enter a number with at most three decimals, for example 1.5.",
      ),
    unit: optional(30),
    isMandatory: z.boolean(),
    suppliedBy: supplier,
    product: z.custom<LinkedProduct | null>(),
  })
  .refine((item) => item.unit === "" || item.quantity !== "", {
    path: ["quantity"],
    message: "A unit needs a quantity.",
  });

export const contentSchema = z.object({
  categoryId: z.string().min(1, "Choose a category."),
  name: text("Name", 200),
  shortDescription: text("Short description", 300),
  description: text("Description", 4000),
  instructions: optional(4000),
  locationNotes: optional(1000),
  durationMinutes: whole(15, 1440, "Enter minutes from 15 to 1440.").refine(
    (value) => !/^\d+$/.test(value) || Number(value) % 15 === 0,
    "Use steps of 15 minutes, for example 90.",
  ),
  requiredPandits: whole(1, 100, "Enter a whole number from 1 to 100."),
  languages: z.string().superRefine((value, context) => {
    const languages = parseLanguages(value);
    const refuse = (message: string) => context.addIssue({ code: "custom", message });
    if (languages.length > 10) refuse("Enter at most 10 languages.");
    else if (languages.some((language) => language.length > 40))
      refuse("Use 40 characters or fewer for each language.");
    else if (languages.some((language) => language.includes("|")))
      refuse("Separate languages with commas.");
    else if (new Set(languages.map((language) => language.toLowerCase())).size < languages.length)
      refuse("Enter each language once.");
  }),
  basePrice: amount,
  displayOrder,
  charges: z.array(chargeSchema).max(limits.charges, `Use at most ${limits.charges} charges.`),
  samagriArrangement: supplier,
  samagri: z.array(samagriSchema).max(limits.samagri, `Use at most ${limits.samagri} items.`),
});
export type ContentForm = z.infer<typeof contentSchema>;

export const newCharge: ContentForm["charges"][number] = { name: "", description: "", amount: "" };
export const newSamagriItem = (
  suppliedBy: ContentForm["samagriArrangement"] | undefined,
): ContentForm["samagri"][number] => ({
  name: "",
  description: "",
  quantity: "",
  unit: "",
  isMandatory: true,
  suppliedBy: suppliedBy ?? "customer",
  product: null,
});

/** A new Pooja has no arrangement yet: it has to be chosen. */
export function toForm(revision: PoojaRevision | null): Partial<ContentForm> {
  if (!revision) {
    return {
      categoryId: "",
      name: "",
      shortDescription: "",
      description: "",
      instructions: "",
      locationNotes: "",
      durationMinutes: "",
      requiredPandits: "1",
      languages: "",
      basePrice: "",
      displayOrder: "0",
      charges: [],
      samagri: [],
    };
  }
  return {
    categoryId: revision.categoryId,
    name: revision.name,
    shortDescription: revision.shortDescription,
    description: revision.description,
    instructions: revision.instructions ?? "",
    locationNotes: revision.locationNotes ?? "",
    durationMinutes: String(revision.durationMinutes),
    requiredPandits: String(revision.requiredPandits),
    languages: revision.languages.join(", "),
    basePrice: toRupeesText(revision.basePriceMinor),
    displayOrder: String(revision.displayOrder),
    charges: revision.charges.map(({ name, description, amountMinor }) => ({
      name,
      description,
      amount: toRupeesText(amountMinor),
    })),
    samagriArrangement: revision.samagriArrangement,
    samagri: revision.samagri.map((item) => ({
      name: item.name,
      description: item.description ?? "",
      quantity: item.quantity === null ? "" : String(item.quantity),
      unit: item.unit ?? "",
      isMandatory: item.isMandatory,
      suppliedBy: item.suppliedBy,
      product: item.product,
    })),
  };
}

export const toContentInput = (values: ContentForm): PoojaContentInput => ({
  categoryId: values.categoryId,
  name: values.name,
  shortDescription: values.shortDescription,
  description: values.description,
  instructions: emptyToNull(values.instructions),
  locationNotes: emptyToNull(values.locationNotes),
  durationMinutes: Number(values.durationMinutes),
  requiredPandits: Number(values.requiredPandits),
  languages: parseLanguages(values.languages),
  basePriceMinor: parseRupees(values.basePrice)!,
  displayOrder: Number(values.displayOrder),
  charges: values.charges.map(({ name, description, amount: rupees }) => ({
    name,
    description,
    amountMinor: parseRupees(rupees)!,
  })),
  samagriArrangement: values.samagriArrangement,
  samagri: values.samagri.map(({ product, quantity, unit, description, ...item }) => ({
    ...item,
    description: emptyToNull(description),
    quantity: quantity === "" ? null : Number(quantity),
    unit: emptyToNull(unit),
    productId: product?.id ?? null,
  })),
});

const formNames: Record<string, string> = {
  basePriceMinor: "basePrice",
  amountMinor: "amount",
  productId: "product",
};

/** The server's messages by the names of the form: `samagri[1].productId` is `samagri.1.product` there. */
export function serverFieldErrors(error: unknown): [field: string, message: string][] {
  return Object.entries(getFieldErrors(error)).map(([field, message]) => [
    field
      .replace(/\[(\d+)\]/g, ".$1")
      .split(".")
      .map((part) => formNames[part] ?? part)
      .join("."),
    message,
  ]);
}

const comparedFields = {
  name: "name",
  categoryId: "category",
  shortDescription: "short description",
  description: "description",
  instructions: "instructions",
  locationNotes: "place",
  durationMinutes: "duration",
  requiredPandits: "number of Pandits",
  languages: "languages",
  basePriceMinor: "base price",
  charges: "optional charges",
  samagriArrangement: "samagri arrangement",
  samagri: "samagri checklist",
  displayOrder: "display order",
} satisfies Partial<Record<keyof PoojaRevision, string>>;

/** Which parts of the content differ, for whoever decides about the new version. */
export function changedParts(before: PoojaRevision, after: PoojaRevision): string[] {
  const comparable = (revision: PoojaRevision, field: keyof typeof comparedFields) =>
    JSON.stringify(
      field === "samagri"
        ? revision.samagri.map(({ product, ...item }) => [
            item.name,
            item.description,
            item.quantity,
            item.unit,
            item.isMandatory,
            item.suppliedBy,
            product?.id ?? null,
          ])
        : revision[field],
    );
  return (Object.keys(comparedFields) as (keyof typeof comparedFields)[])
    .filter((field) => comparable(before, field) !== comparable(after, field))
    .map((field) => comparedFields[field]);
}

export function formatDuration(minutes: number): string {
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  return [hours > 0 ? `${hours} h` : "", rest > 0 ? `${rest} min` : ""].filter(Boolean).join(" ");
}

export const pageSizes = [20, 50, 100];

/** The list's state is kept in the page address, as for Pandits. What is not valid is ignored. */
export function readQuery(params: URLSearchParams): PoojaQuery {
  const number = (name: string) => {
    const value = params.get(name) ?? "";
    return /^[1-9]\d{0,5}$/.test(value) ? Number(value) : undefined;
  };
  const status = params.get("status") ?? "";
  const categoryId = params.get("category") ?? "";
  const pageSize = number("pageSize");
  return {
    search: (params.get("search") ?? "").trim().slice(0, limits.search),
    categoryId: /^[0-9a-f-]{36}$/i.test(categoryId) ? categoryId : "",
    status: Object.hasOwn(statusLabels, status) ? (status as PoojaStatus) : "",
    page: number("page") ?? 1,
    pageSize: pageSize && pageSizes.includes(pageSize) ? pageSize : 20,
  };
}

export function writeQuery(query: PoojaQuery): URLSearchParams {
  const params = new URLSearchParams();
  if (query.search) params.set("search", query.search);
  if (query.categoryId) params.set("category", query.categoryId);
  if (query.status) params.set("status", query.status);
  if (query.page > 1) params.set("page", String(query.page));
  if (query.pageSize !== 20) params.set("pageSize", String(query.pageSize));
  return params;
}
