import type { AdminUser } from "@/features/access-control/types";
import type { PagedResult } from "@/api/types";

import type {
  AdminFoodBusiness,
  AdminFoodOutlet,
  FoodBusinessListItem,
  FoodMember,
  FoodOutletCommon,
  FoodOutletListItem,
  PartnerFoodBusiness,
  PartnerFoodOutlet,
} from "./types";

/** Invented data. No real business, person, phone number or licence. */
export const businessId = "11111111-1111-4111-8111-111111111111";
export const otherBusinessId = "22222222-2222-4222-8222-222222222222";
export const outletId = "33333333-3333-4333-8333-333333333333";
export const secondOutletId = "44444444-4444-4444-8444-444444444444";
export const ownerUserId = "55555555-5555-4555-8555-555555555555";
export const staffUserId = "66666666-6666-4666-8666-666666666666";

export function page<T>(items: T[], totalCount = items.length): PagedResult<T> {
  return { items, page: 1, pageSize: 20, totalCount };
}

export const account = (over: Partial<AdminUser> = {}): AdminUser => ({
  id: ownerUserId,
  displayName: "Olivia Owner",
  maskedPhone: "+91******0001",
  isActive: true,
  roles: ["CUSTOMER"],
  createdAtUtc: "2026-12-01T08:00:00Z",
  version: "u1",
  ...over,
});

export const listItem = (over: Partial<FoodBusinessListItem> = {}): FoodBusinessListItem => ({
  id: businessId,
  legalName: "Test Kitchen Private Limited",
  displayName: "Test Kitchen",
  status: "pending_approval",
  rejectionReason: null,
  isArchived: false,
  previousBusinessId: null,
  appliedAtUtc: "2026-12-20T08:00:00Z",
  version: "b1-1",
  ...over,
});

export const adminBusiness = (over: Partial<AdminFoodBusiness> = {}): AdminFoodBusiness => ({
  id: businessId,
  names: {
    legalName: "Test Kitchen Private Limited",
    displayName: "Test Kitchen",
    version: "g1-7",
  },
  status: "pending_approval",
  contact: { contactPhone: "+910000000001", contactEmail: null, gstin: null },
  previousBusinessId: null,
  rejection: null,
  archive: null,
  version: "b1-1",
  ...over,
});

export const partnerBusiness = (over: Partial<PartnerFoodBusiness> = {}): PartnerFoodBusiness => ({
  id: businessId,
  legalName: "Test Kitchen Private Limited",
  displayName: "Test Kitchen",
  status: "approved",
  role: "owner",
  contact: { contactPhone: "+910000000001", contactEmail: null, gstin: null },
  previousBusinessId: null,
  rejection: null,
  ...over,
});

export const member = (over: Partial<FoodMember> = {}): FoodMember => ({
  id: "member-1",
  businessId,
  userId: ownerUserId,
  role: "owner",
  isActive: true,
  accountIsActive: true,
  outletIds: [],
  version: "m1-1",
  ...over,
});

export const outletRow = (over: Partial<FoodOutletListItem> = {}): FoodOutletListItem => ({
  id: outletId,
  businessId,
  kind: "restaurant",
  name: "Station Road",
  city: "Pune",
  status: "active",
  isArchived: false,
  licenceExpiresOn: "2027-06-30",
  licenceInReview: false,
  isPaused: false,
  version: "o1-1",
  ...over,
});

export const common = (over: Partial<FoodOutletCommon> = {}): FoodOutletCommon => ({
  kind: "restaurant",
  status: "active",
  businessStatus: "approved",
  profile: {
    name: "Station Road",
    description: null,
    contactPhone: "+910000000002",
    addressLine1: "1 Test Street",
    addressLine2: null,
    city: "Pune",
    state: "Maharashtra",
    postalCode: "411001",
    country: "IN",
    latitude: null,
    longitude: null,
    timeZoneId: "Asia/Kolkata",
  },
  services: { dineIn: true, takeaway: true, delivery: false },
  hours: [{ day: "monday", opensAt: "09:00", closesAt: "21:00" }],
  closures: [],
  deliveryPostalCodes: [],
  orderTerms: { minimumOrderMinor: 0, deliveryFeeMinor: 0, collectionInstructions: null },
  cashOnDelivery: { enabled: false, maximumMinor: null },
  pause: { isPaused: false, pausedAtUtc: null, pausedUntilUtc: null, version: "p1-1" },
  orders: { isDiscoverable: true, takeaway: "accepted", delivery: "fulfilment_not_offered" },
  ...over,
});

const verified = { number: "10000000000001", expiresOn: "2027-06-30" };

export const adminOutlet = (
  outlet: Partial<FoodOutletCommon> = {},
  over: Partial<AdminFoodOutlet> = {},
): AdminFoodOutlet => ({
  id: outletId,
  businessId,
  outlet: common(outlet),
  licence: {
    verified: { ...verified, verifiedAtUtc: "2026-12-21T08:00:00Z", verifiedByUserId: "admin-1" },
    submitted: null,
    lastRefusal: null,
  },
  archive: null,
  version: "o1-1",
  ...over,
});

export const partnerOutlet = (
  outlet: Partial<FoodOutletCommon> = {},
  over: Partial<PartnerFoodOutlet> = {},
): PartnerFoodOutlet => ({
  id: outletId,
  businessId,
  outlet: common(outlet),
  licence: { verified, inReview: null, lastRefusal: null },
  version: "o1-1",
  ...over,
});
