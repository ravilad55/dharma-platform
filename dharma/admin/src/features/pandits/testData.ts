import type {
  AdminPandit,
  OwnPandit,
  PanditListItem,
  PanditMember,
  VerificationStep,
} from "./types";

/** Invented data. No real person. */
export const panditId = "77777777-7777-4777-8777-777777777777";
export const linkedUserId = "88888888-8888-4888-8888-888888888888";
export const otherUserId = "99999999-9999-4999-8999-999999999999";
export const adminUserId = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";

const profile = {
  displayName: "Pandit Asha Joshi",
  description: "Homam at home",
  experienceYears: 12,
  city: "Pune",
  state: "Maharashtra",
  languages: ["Marathi", "Sanskrit"],
};

export const listItem = (over: Partial<PanditListItem> = {}): PanditListItem => ({
  id: panditId,
  displayName: profile.displayName,
  city: profile.city,
  state: profile.state,
  providerStatus: "inactive",
  verificationStatus: "pending",
  missing: ["provider_inactive", "not_verified", "no_active_member"],
  createdAtUtc: "2026-12-30T08:00:00Z",
  ...over,
});

/** With an account, awaiting verification. */
export const adminPandit = (over: Partial<AdminPandit> = {}): AdminPandit => ({
  id: panditId,
  legalName: "Asha Ramesh Joshi",
  profile,
  provider: { id: "provider-1", status: "inactive", deactivation: null, version: "v1-4" },
  verification: { status: "pending", verifiedAtUtc: null, verifiedByUserId: null },
  missing: ["provider_inactive", "not_verified"],
  createdAtUtc: "2026-12-30T08:00:00Z",
  version: "d1-3",
  ...over,
});

export const verifiedPandit = (over: Partial<AdminPandit> = {}) =>
  adminPandit({
    verification: {
      status: "verified",
      verifiedAtUtc: "2026-12-31T08:00:00Z",
      verifiedByUserId: adminUserId,
    },
    missing: ["provider_inactive"],
    ...over,
  });

export const activePandit = () =>
  verifiedPandit({
    provider: { id: "provider-1", status: "active", deactivation: null, version: "v1-5" },
    missing: [],
  });

export const panditMember = (over: Partial<PanditMember> = {}): PanditMember => ({
  id: "member-1",
  userId: linkedUserId,
  status: "active",
  accountIsActive: true,
  version: "m1-2",
  ...over,
});

export const submitted: VerificationStep = {
  number: 1,
  fromStatus: null,
  toStatus: "pending",
  reason: null,
  note: null,
  checks: [],
  decidedByUserId: adminUserId,
  atUtc: "2026-12-30T08:00:00Z",
};

export const ownPandit = (over: Partial<OwnPandit> = {}): OwnPandit => ({
  id: panditId,
  profile,
  providerStatus: "inactive",
  verificationStatus: "pending",
  membershipStatus: "active",
  missing: ["provider_inactive", "not_verified"],
  ...over,
});
