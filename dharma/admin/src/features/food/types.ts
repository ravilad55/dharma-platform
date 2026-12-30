/** Contracts of the food endpoints (backend/src/Dharma.Admin.Api/Controllers/FoodRequests.cs and FoodResponses.cs). */

export type FoodBusinessStatus = "pending_approval" | "approved" | "suspended" | "rejected";
export type FoodOutletStatus = "draft" | "active" | "deactivated";
export type FoodOutletKind = "restaurant" | "cloud_kitchen";
export type FoodMemberRole = "owner" | "manager" | "kitchen_staff";
export type FoodRejectionReason =
  | "not_vegetarian"
  | "licence_invalid"
  | "documents_incomplete"
  | "duplicate_application"
  | "not_eligible"
  | "other";
export type FoodArchiveReason = "withdrawn" | "rejected" | "business_closed" | "other";
export type FoodLicenceRefusalReason =
  "licence_not_found" | "licence_details_mismatch" | "licence_not_in_force" | "licence_expired";
export type FoodDay =
  "monday" | "tuesday" | "wednesday" | "thursday" | "friday" | "saturday" | "sunday";
/** `accepted`, or the first obstacle that the order rules of the server name. */
export type FoodOrderState =
  | "accepted"
  | "business_not_approved"
  | "business_suspended"
  | "outlet_inactive"
  | "licence_missing"
  | "licence_expired"
  | "outlet_not_configured"
  | "fulfilment_not_offered"
  | "temporarily_closed"
  | "outside_opening_hours"
  | "outlet_paused";

/** Something that is changed with `If-Match`: its `version` is the one the user saw. */
export interface Versioned {
  id: string;
  version: string;
}

// ---- businesses ----

export interface FoodBusinessQuery {
  status: FoodBusinessStatus | "";
  /** Only archived ones instead of only the others. */
  archived: boolean;
  page: number;
  pageSize: number;
}

export interface FoodBusinessListItem extends Versioned {
  legalName: string;
  displayName: string;
  status: FoodBusinessStatus;
  rejectionReason: FoodRejectionReason | null;
  isArchived: boolean;
  previousBusinessId: string | null;
  appliedAtUtc: string;
}

export interface FoodNames {
  legalName: string;
  displayName: string;
}

export interface FoodContact {
  contactPhone: string;
  contactEmail: string | null;
  gstin: string | null;
}

export interface FoodArchiveEntry {
  reason: FoodArchiveReason;
  note: string | null;
  archivedAtUtc: string;
  archivedByUserId: string;
}

export interface AdminFoodBusiness extends Versioned {
  /** With a version of its own. */
  names: FoodNames & { version: string };
  status: FoodBusinessStatus;
  contact: FoodContact;
  previousBusinessId: string | null;
  rejection: {
    reason: FoodRejectionReason;
    note: string | null;
    rejectedAtUtc: string;
    rejectedByUserId: string;
  } | null;
  archive: FoodArchiveEntry | null;
}

/** Without notes, administrators and archive entries: those are internal. */
export interface PartnerFoodBusiness extends FoodNames {
  id: string;
  status: FoodBusinessStatus;
  role: FoodMemberRole;
  /** Only for owners. */
  contact: FoodContact | null;
  previousBusinessId: string | null;
  rejection: { reason: FoodRejectionReason; rejectedAtUtc: string } | null;
}

export interface FoodOwnerAlert {
  businessId: string;
  code: string;
}

export interface FoodApplicationInput extends FoodNames, FoodContact {
  previousBusinessId: string | null;
}

export interface FoodDecisionInput<TReason extends string> {
  reason: TReason;
  note: string | null;
}

// ---- members ----

export interface FoodMember extends Versioned {
  businessId: string;
  userId: string;
  role: FoodMemberRole;
  /** False after a revocation. */
  isActive: boolean;
  accountIsActive: boolean;
  outletIds: string[];
}

export interface FoodMemberInput {
  userId: string;
  role: FoodMemberRole;
  outletIds: string[];
}

export type FoodPreviousOwner = "manager" | "kitchen_staff" | "revoke";

// ---- outlets ----

export interface FoodOutletListItem extends Versioned {
  businessId: string;
  kind: FoodOutletKind;
  name: string;
  city: string;
  status: FoodOutletStatus;
  isArchived: boolean;
  licenceExpiresOn: string | null;
  licenceInReview: boolean;
  isPaused: boolean;
}

export interface FoodOutletProfile {
  name: string;
  description: string | null;
  contactPhone: string;
  addressLine1: string;
  addressLine2: string | null;
  city: string;
  state: string;
  postalCode: string;
  country: string;
  latitude: number | null;
  longitude: number | null;
  timeZoneId: string;
}

export interface FoodServices {
  dineIn: boolean;
  takeaway: boolean;
  delivery: boolean;
}

export interface FoodPeriod {
  /** The day on which it opens. */
  day: FoodDay;
  /** `HH:mm` in the outlet's time zone. */
  opensAt: string;
  /** At or before the opening time means the next day. */
  closesAt: string;
}

export interface FoodClosure {
  id: string;
  startsAtUtc: string;
  endsAtUtc: string;
  reason: string | null;
}

export interface FoodPause {
  isPaused: boolean;
  pausedAtUtc: string | null;
  /** Null: until somebody resumes. */
  pausedUntilUtc: string | null;
  /** For pause and resume only. */
  version: string;
}

/** Amounts in paise. */
export interface FoodOrderTerms {
  /** For delivery only. 0: none. */
  minimumOrderMinor: number;
  /** The same for every delivery. 0: free. */
  deliveryFeeMinor: number;
  collectionInstructions: string | null;
}

export interface FoodCashTerms {
  /** Cash for delivery and takeaway. */
  enabled: boolean;
  /** Paise, for the whole order with delivery fee and tax. Null: no maximum. */
  maximumMinor: number | null;
}

export interface FoodOutletCommon {
  kind: FoodOutletKind;
  status: FoodOutletStatus;
  businessStatus: FoodBusinessStatus;
  profile: FoodOutletProfile;
  services: FoodServices | null;
  hours: FoodPeriod[] | null;
  closures: FoodClosure[];
  /** Where it delivers. Empty: nowhere, also if `orders.delivery` is `accepted`. */
  deliveryPostalCodes: string[];
  orderTerms: FoodOrderTerms;
  cashOnDelivery: FoodCashTerms;
  pause: FoodPause;
  orders: { isDiscoverable: boolean; takeaway: FoodOrderState; delivery: FoodOrderState };
}

export interface FoodLicenceDocument {
  number: string;
  /** `yyyy-MM-dd`, the last valid day. */
  expiresOn: string;
}

export interface FoodLicenceRefusal {
  reason: FoodLicenceRefusalReason;
  refusedAtUtc: string;
}

/** What administrators and members see alike. */
export interface FoodOutlet extends Versioned {
  businessId: string;
  outlet: FoodOutletCommon;
}

export interface AdminFoodOutlet extends FoodOutlet {
  licence: {
    verified: (FoodLicenceDocument & { verifiedAtUtc: string; verifiedByUserId: string }) | null;
    submitted: (FoodLicenceDocument & { submittedAtUtc: string; submittedByUserId: string }) | null;
    lastRefusal: FoodLicenceRefusal | null;
  };
  archive: FoodArchiveEntry | null;
}

export interface PartnerFoodOutlet extends FoodOutlet {
  licence: {
    verified: FoodLicenceDocument | null;
    inReview: FoodLicenceDocument | null;
    lastRefusal: FoodLicenceRefusal | null;
  };
}

export interface FoodOutletInput extends FoodOutletProfile {
  kind: FoodOutletKind;
}

export interface FoodOutletContactInput {
  contactPhone: string;
  description: string | null;
}

export interface FoodClosureInput {
  /** Instants with `Z`. */
  startsAt: string;
  endsAt: string;
  reason: string | null;
}
