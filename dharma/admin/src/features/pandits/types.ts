import type { FoodDecisionInput } from "@/features/food/types";

export type ProviderStatus = "active" | "inactive";
export type VerificationStatus = "pending" | "verified" | "rejected" | "revoked";
/** What still stands in the way of a working Pandit. */
export type MissingRequirement = "provider_inactive" | "not_verified" | "no_active_member";

export type VerificationCheck =
  "identity_seen" | "phone_confirmed" | "conversation_held" | "reference_contacted";
export interface CheckResult {
  check: VerificationCheck;
  passed: boolean;
}

export type RejectionReason =
  | "identity_not_confirmed"
  | "phone_not_confirmed"
  | "conversation_not_satisfactory"
  | "reference_not_confirmed"
  | "other";
export type RevocationReason =
  "information_incorrect" | "quality_concern" | "requested_by_pandit" | "other";
export type DeactivationReason = "requested_by_pandit" | "quality_concern" | "other";

/** A reason of the API and an internal note. */
export type ReasonInput<TReason extends string> = FoodDecisionInput<TReason>;

export interface PanditProfile {
  displayName: string;
  description: string | null;
  experienceYears: number;
  city: string;
  state: string;
  languages: string[];
}

export type PanditProfileInput = PanditProfile & { legalName: string };

export interface AdminPandit {
  id: string;
  legalName: string;
  profile: PanditProfile;
  provider: {
    id: string;
    status: ProviderStatus;
    deactivation: {
      reason: DeactivationReason;
      note: string | null;
      deactivatedAtUtc: string;
      deactivatedByUserId: string;
    } | null;
    /** For activating and deactivating. */
    version: string;
  };
  verification: {
    status: VerificationStatus;
    verifiedAtUtc: string | null;
    verifiedByUserId: string | null;
  };
  missing: MissingRequirement[];
  createdAtUtc: string;
  /** For the profile and for decisions about the verification. */
  version: string;
}

export interface PanditListItem {
  id: string;
  displayName: string;
  city: string;
  state: string;
  providerStatus: ProviderStatus;
  verificationStatus: VerificationStatus;
  missing: MissingRequirement[];
  createdAtUtc: string;
}

export interface PanditQuery {
  search: string;
  providerStatus: ProviderStatus | "";
  verificationStatus: VerificationStatus | "";
  page: number;
  pageSize: number;
}

export interface VerificationStep {
  number: number;
  fromStatus: VerificationStatus | null;
  toStatus: VerificationStatus;
  reason: string | null;
  note: string | null;
  checks: CheckResult[];
  decidedByUserId: string;
  atUtc: string;
}

export interface PanditMember {
  id: string;
  userId: string;
  status: "active" | "revoked";
  /** Whether the account can sign in at all. */
  accountIsActive: boolean;
  version: string;
}

/** What a Pandit sees of the own profile. No reasons, notes, checks or administrators. */
export interface OwnPandit {
  id: string;
  profile: PanditProfile;
  providerStatus: ProviderStatus;
  verificationStatus: VerificationStatus;
  membershipStatus: string;
  missing: MissingRequirement[];
}
