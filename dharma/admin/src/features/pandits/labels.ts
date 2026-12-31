import type {
  DeactivationReason,
  MissingRequirement,
  ProviderStatus,
  RejectionReason,
  RevocationReason,
  VerificationCheck,
  VerificationStatus,
} from "./types";

export const providerStatusLabels: Record<ProviderStatus, string> = {
  active: "Active",
  inactive: "Inactive",
};

export const verificationStatusLabels: Record<VerificationStatus, string> = {
  pending: "Awaiting verification",
  verified: "Verified",
  rejected: "Rejected",
  revoked: "Verification revoked",
};

/** For administrators. */
export const missingLabels: Record<MissingRequirement, string> = {
  provider_inactive: "Not active",
  not_verified: "Not verified",
  no_active_member: "No account that can sign in",
};

export const checkLabels: Record<VerificationCheck, string> = {
  identity_seen: "Identity seen",
  phone_confirmed: "Phone number confirmed",
  conversation_held: "Conversation held",
  reference_contacted: "Reference contacted",
};

export const rejectionReasonLabels: Record<RejectionReason, string> = {
  identity_not_confirmed: "Identity not confirmed",
  phone_not_confirmed: "Phone number not confirmed",
  conversation_not_satisfactory: "Conversation not satisfactory",
  reference_not_confirmed: "Reference not confirmed",
  other: "Other",
};

export const revocationReasonLabels: Record<RevocationReason, string> = {
  information_incorrect: "Information incorrect",
  quality_concern: "Quality concern",
  requested_by_pandit: "Requested by the Pandit",
  other: "Other",
};

export const deactivationReasonLabels: Record<DeactivationReason, string> = {
  requested_by_pandit: "Requested by the Pandit",
  quality_concern: "Quality concern",
  other: "Other",
};

/** Of a step in the history, which may be a rejection or a revocation. */
export const stepReasonLabels: Record<string, string> = {
  ...rejectionReasonLabels,
  ...revocationReasonLabels,
};

/** Shown wherever a verification is shown. */
export const verificationMeaning =
  "Dharma's own checks. Not a government accreditation or a legal certification.";
