import { z } from "zod";

import { normalizeApiError } from "@/api/errors";

import {
  archiveReasonLabels,
  licenceRefusalLabels,
  options,
  rejectionReasonLabels,
} from "./labels";
import type {
  FoodArchiveReason,
  FoodBusinessStatus,
  FoodLicenceRefusalReason,
  FoodMemberRole,
  FoodRejectionReason,
} from "./types";

/**
 * Client-side copies of the server's input rules (FoodInput and the food domain), so that most mistakes
 * are caught before a request. The server checks everything again and is authoritative.
 */
export const noteLimit = 500;

const requiredText = (label: string, max: number) =>
  z.string().trim().min(1, `${label} is required.`).max(max, `Use ${max} characters or fewer.`);
const optionalText = (max: number) => z.string().trim().max(max, `Use ${max} characters or fewer.`);

const contactPhone = z
  .string()
  .transform((value) => value.replace(/[\s-]/g, ""))
  .pipe(
    z
      .string()
      .regex(/^\+\d{8,15}$/, "Enter the number with country code, for example +919876543210."),
  );

export const namesSchema = z.object({
  legalName: requiredText("Legal name", 200),
  displayName: requiredText("Display name", 200),
});
export type NamesValues = z.infer<typeof namesSchema>;

export const contactSchema = z.object({
  contactPhone,
  contactEmail: optionalText(254).refine(
    (value) => value === "" || /^[^\s@]+@[^\s@]+$/.test(value),
    "Enter a valid email address.",
  ),
  gstin: optionalText(15).refine(
    (value) => value === "" || /^[0-9A-Za-z]{15}$/.test(value),
    "A GSTIN has 15 letters and digits.",
  ),
});
export type ContactValues = z.infer<typeof contactSchema>;

export const applicationSchema = namesSchema.extend(contactSchema.shape);
export type ApplicationValues = z.infer<typeof applicationSchema>;
export const applicationFields = [
  "legalName",
  "displayName",
  "contactPhone",
  "contactEmail",
  "gstin",
] as const satisfies readonly (keyof ApplicationValues)[];

const coordinate = (limit: number, label: string) =>
  z
    .string()
    .trim()
    .refine(
      (value) =>
        value === "" || (/^-?\d+(\.\d+)?$/.test(value) && Math.abs(Number(value)) <= limit),
      `${label} is a number from -${limit} to ${limit}.`,
    );

export const outletSchema = z
  .object({
    kind: z.enum(["restaurant", "cloud_kitchen"]),
    name: requiredText("Name", 200),
    description: optionalText(500),
    contactPhone,
    addressLine1: requiredText("Address", 300),
    addressLine2: optionalText(300),
    city: requiredText("City", 100),
    state: requiredText("State", 100),
    postalCode: requiredText("Postal code", 20),
    country: z
      .string()
      .trim()
      .regex(/^[A-Za-z]{2}$/, "Use the two-letter country code, for example IN."),
    latitude: coordinate(90, "Latitude"),
    longitude: coordinate(180, "Longitude"),
    timeZoneId: requiredText("Time zone", 64),
  })
  .refine((values) => (values.latitude === "") === (values.longitude === ""), {
    path: ["longitude"],
    message: "Enter both latitude and longitude, or neither.",
  });
export type OutletValues = z.infer<typeof outletSchema>;
export const outletFields = [
  "kind",
  "name",
  "description",
  "contactPhone",
  "addressLine1",
  "addressLine2",
  "city",
  "state",
  "postalCode",
  "country",
  "latitude",
  "longitude",
  "timeZoneId",
] as const satisfies readonly (keyof OutletValues)[];

export const outletContactSchema = z.object({ contactPhone, description: optionalText(500) });
export type OutletContactValues = z.infer<typeof outletContactSchema>;

const time = z.string().regex(/^\d{2}:\d{2}$/, "Enter a time.");
export const hoursSchema = z.object({
  periods: z
    .array(
      z
        .object({
          day: z.enum([
            "monday",
            "tuesday",
            "wednesday",
            "thursday",
            "friday",
            "saturday",
            "sunday",
          ]),
          opensAt: time,
          closesAt: time,
        })
        .refine((period) => period.opensAt !== period.closesAt || period.opensAt === "00:00", {
          path: ["closesAt"],
          message: "Opening and closing times must differ. Use 00:00 to 00:00 for a whole day.",
        }),
    )
    .max(70, "Use at most 70 opening periods."),
});
export type HoursValues = z.infer<typeof hoursSchema>;

export const deliveryAreaLimit = 200;

/** ₹10,000 and ₹1,000. The server has the same limits against typing mistakes. */
export const maxMinimumOrderMinor = 1_000_000;
export const maxDeliveryFeeMinor = 100_000;
export const maxCashMaximumMinor = 5_000_000;
export const collectionInstructionsLimit = 300;

/** PIN codes as people type or paste them, separated by spaces, commas, semicolons or lines. Each is kept once. */
export function parsePostalCodes(text: string): { codes: string[]; invalid: string[] } {
  const entries = [...new Set(text.split(/[\s,;]+/).filter(Boolean))];
  const isPostalCode = (entry: string) => /^[1-9][0-9]{5}$/.test(entry);
  return {
    codes: entries.filter(isPostalCode).sort(),
    invalid: entries.filter((entry) => !isPostalCode(entry)),
  };
}

export const licenceSchema = z.object({
  number: z
    .string()
    .trim()
    .regex(/^\d{14}$/, "An FSSAI licence number has 14 digits."),
  expiresOn: z.string().regex(/^\d{4}-\d{2}-\d{2}$/, "Enter the last valid day."),
});
export type LicenceValues = z.infer<typeof licenceSchema>;

/** A reason must be chosen, and `other` is explained in a note. */
export const decisionSchema = z
  .object({
    reason: z.string().min(1, "Choose a reason."),
    note: optionalText(noteLimit),
  })
  .refine((values) => values.reason !== "other" || values.note !== "", {
    path: ["note"],
    message: 'The reason "Other" needs a note.',
  });
export type DecisionValues = z.infer<typeof decisionSchema>;

export const rejectionReasons = options<FoodRejectionReason>(rejectionReasonLabels);
export const licenceRefusalReasons = options<FoodLicenceRefusalReason>(licenceRefusalLabels);
export const outletArchiveReasons = options<FoodArchiveReason>(archiveReasonLabels);

/** "Rejected" and "withdrawn" describe an application, so each is offered only where it can be true. */
export function businessArchiveReasons(status: FoodBusinessStatus) {
  return outletArchiveReasons.filter(
    ({ value }) =>
      (value !== "rejected" || status === "rejected") &&
      (value !== "withdrawn" || status === "pending_approval"),
  );
}

/** What each role may do in an outlet it reaches. Only shapes the screen; the server decides. */
export function outletPermissions(role: FoodMemberRole | undefined) {
  return {
    mayManage: role === "owner" || role === "manager",
    mayPause: role !== undefined,
  };
}

export const emptyToNull = (value: string): string | null => value || null;

/** The thing was changed after it was shown. Nothing was saved. */
export function isStale(error: unknown): boolean {
  return normalizeApiError(error).status === 412;
}

/** The answer never came, so a new business or outlet may exist already. */
export function isOutcomeUnknown(error: unknown): boolean {
  const { kind, code } = normalizeApiError(error);
  return kind === "network" || code === "food_outcome_unknown";
}

export function isNotFound(error: unknown): boolean {
  return normalizeApiError(error).status === 404;
}
