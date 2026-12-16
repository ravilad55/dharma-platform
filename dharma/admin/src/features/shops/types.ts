import type { SortDirection } from "@/components/DataTable";

/**
 * Contracts of the admin shop API (backend/src/PoojaSamagri/Application: ShopAccessContracts.cs and
 * ShopAdministration.cs; described in docs/architecture/27-shop-management.md).
 */

/** Who runs a shop: Dharma administrators (no owner) or a partner shop owner (always exactly one). */
export type ShopOperatedBy = "dharma" | "partner";

export type ShopStatusFilter = "all" | "active" | "inactive";

/** Server sort keys. Every sort ends with the shop id, so pages never overlap or skip shops. */
export type ShopSortKey = "name" | "createdAt" | "updatedAt";

/** The owner of a partner shop as the server reports them. Every field is null for a Dharma shop. */
export interface ShopOwnerSummary {
  ownerUserId: string | null;
  /** Null when the owner has not set a name. */
  ownerDisplayName: string | null;
  /** Masked by the server to the country code and last four digits, e.g. +91******3210. */
  ownerMaskedPhone: string | null;
  /** False when the owner's account has been deactivated. */
  ownerIsActive: boolean | null;
}

/** A row of `GET admin/shops`. The shop's contact details are not listed. */
export interface ShopListItem extends ShopOwnerSummary {
  id: string;
  name: string;
  operatedBy: ShopOperatedBy;
  isActive: boolean;
  city: string | null;
  /** Every product of the shop, whatever its state. */
  productCount: number;
  createdAtUtc: string;
  updatedAtUtc: string;
  /** Sent back as If-Match on changes. */
  version: string;
}

/** The shop as every shop command returns it. */
export interface ShopDetail {
  id: string;
  name: string;
  operatedBy: ShopOperatedBy;
  ownerUserId: string | null;
  description: string | null;
  /** The shop's business contact details (not the owner's personal phone). */
  contactPhone: string | null;
  contactEmail: string | null;
  city: string | null;
  isActive: boolean;
  createdAtUtc: string;
  updatedAtUtc: string;
  version: string;
}

/** `GET admin/shops/{id}`: the command result plus the owner summary and the product count. */
export interface ShopView extends ShopDetail, ShopOwnerSummary {
  productCount: number;
}

/** What the status and ownership dialogs need. Both a list row and the detail have it. */
export type ShopRef = Pick<
  ShopListItem,
  "id" | "name" | "operatedBy" | "isActive" | "productCount" | "version" | keyof ShopOwnerSummary
>;

export interface ShopListQuery {
  search?: string;
  /** "" lists both operating types. */
  operatedBy?: "" | ShopOperatedBy;
  status: ShopStatusFilter;
  sortBy: ShopSortKey;
  sortDirection: SortDirection;
  page: number;
  pageSize: number;
}

/** The editable profile. A null optional field is cleared. */
export interface ShopProfileInput {
  name: string;
  description: string | null;
  contactPhone: string | null;
  contactEmail: string | null;
  city: string | null;
}

export interface ShopOwnershipInput {
  operatedBy: ShopOperatedBy;
  /** Required for a partner shop, null for a Dharma shop. */
  ownerUserId: string | null;
}

/** New shops always start inactive; the server has no field to create them active. */
export interface CreateShopInput extends ShopProfileInput, ShopOwnershipInput {}

/** Reason codes the server accepts for a deactivation (ShopRules.DeactivationReasons). */
export type ShopDeactivationReason =
  | "verification_pending"
  | "policy_violation"
  | "quality_issue"
  | "owner_request"
  | "temporarily_closed"
  | "other";

export interface ShopDeactivationInput {
  reason: ShopDeactivationReason;
  /** Kept in the audit record only; the server refuses phone numbers and email addresses in it. */
  explanation: string | null;
}
