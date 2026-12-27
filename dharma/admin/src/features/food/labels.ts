import type {
  FoodArchiveReason,
  FoodBusinessStatus,
  FoodDay,
  FoodLicenceRefusalReason,
  FoodMemberRole,
  FoodOrderState,
  FoodOutletKind,
  FoodOutletStatus,
  FoodPeriod,
  FoodPreviousOwner,
  FoodRejectionReason,
} from "./types";

/** Texts for the codes of the API. The codes themselves are sent and never changed here. */
export const businessStatusLabels: Record<FoodBusinessStatus, string> = {
  pending_approval: "Pending approval",
  approved: "Approved",
  suspended: "Suspended",
  rejected: "Rejected",
};

export const outletStatusLabels: Record<FoodOutletStatus, string> = {
  draft: "Draft",
  active: "Active",
  deactivated: "Deactivated",
};

export const outletKindLabels: Record<FoodOutletKind, string> = {
  restaurant: "Restaurant",
  cloud_kitchen: "Cloud kitchen",
};

export const memberRoleLabels: Record<FoodMemberRole, string> = {
  owner: "Owner",
  manager: "Manager",
  kitchen_staff: "Kitchen staff",
};

export const previousOwnerLabels: Record<FoodPreviousOwner, string> = {
  manager: "Becomes a manager",
  kitchen_staff: "Becomes kitchen staff",
  revoke: "Leaves the business (access is revoked)",
};

export const rejectionReasonLabels: Record<FoodRejectionReason, string> = {
  not_vegetarian: "Not vegetarian",
  licence_invalid: "Licence invalid",
  documents_incomplete: "Documents incomplete",
  duplicate_application: "Duplicate application",
  not_eligible: "Not eligible",
  other: "Other",
};

export const archiveReasonLabels: Record<FoodArchiveReason, string> = {
  withdrawn: "Application withdrawn",
  rejected: "Application rejected",
  business_closed: "Business closed",
  other: "Other",
};

export const licenceRefusalLabels: Record<FoodLicenceRefusalReason, string> = {
  licence_not_found: "Licence not found",
  licence_details_mismatch: "Licence details do not match",
  licence_not_in_force: "Licence not in force",
  licence_expired: "Licence expired",
};

export const orderStateLabels: Record<FoodOrderState, string> = {
  accepted: "Can take orders now",
  business_not_approved: "The business is not approved",
  business_suspended: "The business is suspended",
  outlet_inactive: "The outlet is not active",
  licence_missing: "No verified FSSAI licence",
  licence_expired: "The FSSAI licence has expired",
  outlet_not_configured: "Services or opening hours are missing",
  fulfilment_not_offered: "Not offered",
  temporarily_closed: "Temporarily closed",
  outside_opening_hours: "Outside the opening hours",
  outlet_paused: "Paused",
};

export const dayLabels: Record<FoodDay, string> = {
  monday: "Monday",
  tuesday: "Tuesday",
  wednesday: "Wednesday",
  thursday: "Thursday",
  friday: "Friday",
  saturday: "Saturday",
  sunday: "Sunday",
};

export const days = Object.keys(dayLabels) as FoodDay[];

/** A code that this version of the portal does not know is shown as it is, never hidden. */
export function labelOf<TCode extends string>(labels: Record<TCode, string>, code: TCode): string {
  return labels[code] ?? code;
}

export function options<TCode extends string>(
  labels: Record<TCode, string>,
): { value: TCode; label: string }[] {
  return (Object.keys(labels) as TCode[]).map((value) => ({ value, label: labels[value] }));
}

/** Monday first, as the rest of the page shows them; the server starts on Sunday. */
export function sortedByDay(periods: FoodPeriod[]): FoodPeriod[] {
  return [...periods].sort(
    (a, b) => days.indexOf(a.day) - days.indexOf(b.day) || a.opensAt.localeCompare(b.opensAt),
  );
}
