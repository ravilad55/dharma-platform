/** Contracts of /api/v1/admin/poojas and /api/v1/admin/pooja-categories. Amounts are whole paise. */

export type PoojaPublication = "never_published" | "published" | "unpublished" | "archived";
export type RevisionStatus = "draft" | "pending_approval" | "rejected" | "approved" | "released";
/** What the list can be filtered by. */
export type PoojaStatus =
  Exclude<RevisionStatus, "released"> | Exclude<PoojaPublication, "never_published">;
export type PoojaStep =
  | "created"
  | "revision_started"
  | "submitted"
  | "withdrawn"
  | "approved"
  | "rejected"
  | "published"
  | "unpublished"
  | "archived";
export type SamagriSupplier = "customer" | "dharma" | "pandit";

export interface PoojaCategory {
  id: string;
  name: string;
  description: string | null;
  displayOrder: number;
  isActive: boolean;
  publishedPoojas: number;
  updatedAtUtc: string;
  version: string;
}
export type PoojaCategoryInput = Pick<PoojaCategory, "name" | "description" | "displayOrder">;

export interface PoojaCharge {
  name: string;
  description: string;
  amountMinor: number;
}

/** A product of the Pooja Samagri shop, as far as the checklist needs it. Price and stock stay in the shop. */
export interface LinkedProduct {
  id: string;
  name: string;
  shopName: string;
  isVisibleToCustomers: boolean;
}

interface SamagriItemBase {
  name: string;
  description: string | null;
  quantity: number | null;
  unit: string | null;
  isMandatory: boolean;
  suppliedBy: SamagriSupplier;
}
export type SamagriItem = SamagriItemBase & { product: LinkedProduct | null };

interface ContentBase {
  categoryId: string;
  name: string;
  shortDescription: string;
  description: string;
  instructions: string | null;
  locationNotes: string | null;
  durationMinutes: number;
  requiredPandits: number;
  languages: string[];
  basePriceMinor: number;
  charges: PoojaCharge[];
  samagriArrangement: SamagriSupplier;
  displayOrder: number;
}
export type PoojaContentInput = ContentBase & {
  samagri: (SamagriItemBase & { productId: string | null })[];
};

/** One version of the content. Once released it never changes. */
export type PoojaRevision = ContentBase & {
  id: string;
  number: number;
  status: RevisionStatus;
  currency: string;
  samagri: SamagriItem[];
  createdByUserId: string;
  updatedAtUtc: string;
};

export interface AdminPooja {
  id: string;
  publication: PoojaPublication;
  /** The latest released revision. */
  live: PoojaRevision | null;
  /** The revision that is being worked on. Customers never see it. */
  working: PoojaRevision | null;
  createdAtUtc: string;
  version: string;
}

export interface PoojaListItem {
  id: string;
  name: string;
  categoryId: string;
  publication: PoojaPublication;
  revisionStatus: RevisionStatus;
  liveRevisionNumber: number | null;
  lastRevisionNumber: number;
  durationMinutes: number;
  requiredPandits: number;
  basePriceMinor: number;
  updatedAtUtc: string;
}

export interface PoojaQuery {
  search: string;
  categoryId: string;
  status: PoojaStatus | "";
  page: number;
  pageSize: number;
}

export interface PoojaEvent {
  step: PoojaStep;
  revisionNumber: number;
  note: string | null;
  byUserId: string;
  atUtc: string;
}
