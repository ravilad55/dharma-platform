import { z } from "zod";

import { normalizeApiError } from "@/api/errors";
import type { AdminUser } from "@/features/access-control/types";

import type { ShopDeactivationReason, ShopOperatedBy } from "./types";

/**
 * Client-side copies of the server's shop rules (ShopRules and ShopAdministrationService), so that
 * most mistakes are caught before a request. The server checks everything again and is authoritative:
 * its field messages are shown on the same fields.
 */
export const shopLimits = {
  name: 200,
  description: 500,
  contactPhone: 32,
  contactEmail: 254,
  city: 100,
  explanation: 500,
  search: 100,
} as const;

/** 7 to 15 digits; besides digits only a leading +, spaces, hyphens and brackets. */
export function isPlausiblePhone(value: string): boolean {
  const digits = value.replace(/\D/g, "").length;
  return /^\+?[0-9 ()-]+$/.test(value) && digits >= 7 && digits <= 15;
}

/** A plain address whose domain contains a dot. */
const plainEmail = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

const optionalText = (max: number) => z.string().trim().max(max, `Use ${max} characters or fewer.`);

export const shopProfileSchema = z.object({
  name: z
    .string()
    .trim()
    .min(1, "Name is required.")
    .max(shopLimits.name, `Use ${shopLimits.name} characters or fewer.`),
  description: optionalText(shopLimits.description),
  contactPhone: optionalText(shopLimits.contactPhone).refine(
    (value) => value === "" || isPlausiblePhone(value),
    "Enter a phone number of 7 to 15 digits; only +, spaces, hyphens and brackets are allowed besides digits.",
  ),
  contactEmail: optionalText(shopLimits.contactEmail).refine(
    (value) => value === "" || plainEmail.test(value),
    "Enter a valid email address.",
  ),
  city: optionalText(shopLimits.city),
});
export type ShopProfileValues = z.infer<typeof shopProfileSchema>;

export const shopProfileFields = [
  "name",
  "description",
  "contactPhone",
  "contactEmail",
  "city",
] as const satisfies readonly (keyof ShopProfileValues)[];

const requiredOwner = (message: string) =>
  z.custom<AdminUser | null>((value) => value !== null && value !== undefined, message);

/** A Dharma shop has no owner, so any owner left in the form is ignored. */
const dharmaShopSchema = shopProfileSchema.extend({
  operatedBy: z.enum(["dharma", "partner"]),
  owner: z.custom<AdminUser | null>(),
});
const partnerShopSchema = dharmaShopSchema.extend({
  owner: requiredOwner("Choose the owner of the partner shop."),
});
export type CreateShopValues = z.infer<typeof dharmaShopSchema>;

export function createShopSchema(operatedBy: ShopOperatedBy) {
  return operatedBy === "partner" ? partnerShopSchema : dharmaShopSchema;
}

/** An ownership change must name a new owner for a partner shop, and change something. */
export function ownershipSchema(operatedBy: ShopOperatedBy, currentOwnerUserId: string | null) {
  return z.object({
    operatedBy: z.enum(["dharma", "partner"]),
    owner:
      operatedBy === "partner"
        ? requiredOwner("Choose the new owner.").refine(
            (owner) => owner === null || owner.id !== currentOwnerUserId,
            "This user already owns the shop. Choose a different owner.",
          )
        : z.custom<AdminUser | null>(),
  });
}
export type OwnershipValues = z.infer<ReturnType<typeof ownershipSchema>>;

export const deactivationReasons = [
  { value: "verification_pending", label: "Verification pending" },
  { value: "policy_violation", label: "Policy violation" },
  { value: "quality_issue", label: "Quality issue" },
  { value: "owner_request", label: "Requested by the owner" },
  { value: "temporarily_closed", label: "Temporarily closed" },
  { value: "other", label: "Other" },
] as const satisfies readonly { value: ShopDeactivationReason; label: string }[];

/** The server records every activation with this fixed reason; administrators do not choose one. */
export const activationReason = { code: "admin_activated", label: "Activated by an administrator" };

/**
 * The explanation's content rules (no phone numbers, email addresses or credential-like text) are
 * checked by the server only, whose message then appears on the field.
 */
export const deactivationSchema = z.object({
  reason: z.custom<ShopDeactivationReason | "">(
    (value) => deactivationReasons.some((reason) => reason.value === value),
    "Choose a reason.",
  ),
  explanation: optionalText(shopLimits.explanation),
});
export type DeactivationValues = z.infer<typeof deactivationSchema>;

/**
 * The shop changed after it was shown (412), so the latest must be loaded before trying again. A 428
 * is not the same: the version never reached the server, and reloading the shop would not help.
 */
export function isStaleVersion(error: unknown): boolean {
  return normalizeApiError(error).status === 412;
}
