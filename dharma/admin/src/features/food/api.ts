import { apiClient } from "@/api/client";
import type { PagedResult } from "@/api/types";
import { ifMatch } from "@/features/catalog/api";

import type {
  AdminFoodBusiness,
  AdminFoodOutlet,
  FoodApplicationInput,
  FoodArchiveReason,
  FoodBusinessListItem,
  FoodBusinessQuery,
  FoodClosureInput,
  FoodContact,
  FoodDecisionInput,
  FoodLicenceDocument,
  FoodLicenceRefusalReason,
  FoodMember,
  FoodMemberInput,
  FoodMemberRole,
  FoodNames,
  FoodCashTerms,
  FoodOrderTerms,
  FoodOutlet,
  FoodOutletContactInput,
  FoodOutletInput,
  FoodOutletListItem,
  FoodOutletProfile,
  FoodOwnerAlert,
  FoodPause,
  FoodPeriod,
  FoodPreviousOwner,
  FoodRejectionReason,
  FoodServices,
  PartnerFoodBusiness,
  PartnerFoodOutlet,
  Versioned,
} from "./types";

const segment = encodeURIComponent;

async function get<T>(url: string, signal?: AbortSignal, params?: object): Promise<T> {
  return (await apiClient.get<T>(url, { signal, params })).data;
}

async function post<T>(url: string, version?: string, body?: object): Promise<T> {
  return (await apiClient.post<T>(url, body, version ? ifMatch(version) : undefined)).data;
}

async function put<T>(url: string, version: string, body: object): Promise<T> {
  return (await apiClient.put<T>(url, body, ifMatch(version))).data;
}

/**
 * Changes of one outlet that administrators and members share. The two paths answer differently: only
 * administrators see archive entries and who checked a licence.
 */
function outletApi<TOutlet extends FoodOutlet>(base: string) {
  const url = (id: string, action = "") => `${base}/${segment(id)}${action}`;
  return {
    getOutlet: (id: string, signal?: AbortSignal) => get<TOutlet>(url(id), signal),
    setServices: (outlet: Versioned, services: FoodServices) =>
      put<TOutlet>(url(outlet.id, "/services"), outlet.version, services),
    /** Replaces the whole week. */
    setHours: (outlet: Versioned, periods: FoodPeriod[]) =>
      put<TOutlet>(url(outlet.id, "/hours"), outlet.version, { periods }),
    addClosure: (outlet: Versioned, closure: FoodClosureInput) =>
      post<TOutlet>(url(outlet.id, "/closures"), outlet.version, closure),
    cancelClosure: (outlet: Versioned, closureId: string) =>
      post<TOutlet>(url(outlet.id, `/closures/${segment(closureId)}/cancel`), outlet.version),
    /** `version` is the one of the pause, not of the outlet. `until` null: until somebody resumes. */
    pause: (pause: Versioned, until: string | null) =>
      post<FoodPause>(url(pause.id, "/pause"), pause.version, { until }),
    resume: (pause: Versioned) => post<FoodPause>(url(pause.id, "/resume"), pause.version),
  };
}

export type OutletSettingsApi = Omit<ReturnType<typeof outletApi<FoodOutlet>>, "getOutlet">;

const businesses = "/admin/food/businesses";
const businessUrl = (id: string, action = "") => `${businesses}/${segment(id)}${action}`;
const memberUrl = (member: Pick<FoodMember, "id" | "businessId">, action: string) =>
  businessUrl(member.businessId, `/members/${segment(member.id)}${action}`);
const adminOutletUrl = (id: string, action = "") => `/admin/food/outlets/${segment(id)}${action}`;

type VersionedMember = Pick<FoodMember, "id" | "businessId" | "version">;

/** Repository over /api/v1/admin/food (ADMIN only). */
export const foodAdminApi = {
  listBusinesses: (query: FoodBusinessQuery, signal?: AbortSignal) =>
    get<PagedResult<FoodBusinessListItem>>(businesses, signal, {
      status: query.status || undefined,
      archived: query.archived,
      page: query.page,
      pageSize: query.pageSize,
    }),
  listWithoutOwner: (signal?: AbortSignal) =>
    get<FoodOwnerAlert[]>(`${businesses}/without-owner`, signal),
  getBusiness: (id: string, signal?: AbortSignal) =>
    get<AdminFoodBusiness>(businessUrl(id), signal),
  createBusiness: (input: FoodApplicationInput & { ownerUserId: string }) =>
    post<AdminFoodBusiness>(businesses, undefined, input),
  /** `version` is `names.version`, not the one of the business. */
  rename: (names: Versioned, input: FoodNames) =>
    put<FoodNames & { version: string }>(businessUrl(names.id, "/names"), names.version, input),
  updateContact: (business: Versioned, input: FoodContact) =>
    put<AdminFoodBusiness>(businessUrl(business.id, "/profile"), business.version, input),
  approve: (business: Versioned) =>
    post<AdminFoodBusiness>(businessUrl(business.id, "/approve"), business.version),
  reject: (business: Versioned, input: FoodDecisionInput<FoodRejectionReason>) =>
    post<AdminFoodBusiness>(businessUrl(business.id, "/reject"), business.version, input),
  suspend: (business: Versioned) =>
    post<AdminFoodBusiness>(businessUrl(business.id, "/suspend"), business.version),
  reinstate: (business: Versioned) =>
    post<AdminFoodBusiness>(businessUrl(business.id, "/reinstate"), business.version),
  archiveBusiness: (business: Versioned, input: FoodDecisionInput<FoodArchiveReason>) =>
    post<AdminFoodBusiness>(businessUrl(business.id, "/archive"), business.version, input),

  listMembers: (businessId: string, signal?: AbortSignal) =>
    get<FoodMember[]>(businessUrl(businessId, "/members"), signal),
  addMember: (businessId: string, input: FoodMemberInput) =>
    post<FoodMember>(businessUrl(businessId, "/members"), undefined, input),
  changeRole: (member: VersionedMember, role: FoodMemberRole) =>
    put<FoodMember>(memberUrl(member, "/role"), member.version, { role }),
  assignOutlets: (member: VersionedMember, outletIds: string[]) =>
    put<FoodMember>(memberUrl(member, "/outlets"), member.version, { outletIds }),
  transferOwnership: (
    owner: VersionedMember,
    toMembershipId: string,
    previousOwner: FoodPreviousOwner,
  ) =>
    post<FoodMember>(memberUrl(owner, "/transfer-ownership"), owner.version, {
      toMembershipId,
      previousOwner,
    }),
  revokeMember: (member: VersionedMember) =>
    post<FoodMember>(memberUrl(member, "/revoke"), member.version),
  restoreMember: (member: VersionedMember) =>
    post<FoodMember>(memberUrl(member, "/restore"), member.version),

  listOutlets: (businessId: string, signal?: AbortSignal) =>
    get<FoodOutletListItem[]>(businessUrl(businessId, "/outlets"), signal),
  createOutlet: (businessId: string, input: FoodOutletInput) =>
    post<AdminFoodOutlet>(businessUrl(businessId, "/outlets"), undefined, input),
  ...outletApi<AdminFoodOutlet>("/admin/food/outlets"),
  /** Replaces the whole profile; the kind never changes. */
  updateOutlet: (outlet: Versioned, input: FoodOutletProfile) =>
    put<AdminFoodOutlet>(adminOutletUrl(outlet.id), outlet.version, input),
  activate: (outlet: Versioned) =>
    post<AdminFoodOutlet>(adminOutletUrl(outlet.id, "/activate"), outlet.version),
  deactivate: (outlet: Versioned) =>
    post<AdminFoodOutlet>(adminOutletUrl(outlet.id, "/deactivate"), outlet.version),
  archiveOutlet: (outlet: Versioned, input: FoodDecisionInput<FoodArchiveReason>) =>
    post<AdminFoodOutlet>(adminOutletUrl(outlet.id, "/archive"), outlet.version, input),
  submitLicence: (outlet: Versioned, input: FoodLicenceDocument) =>
    post<AdminFoodOutlet>(adminOutletUrl(outlet.id, "/licence/submit"), outlet.version, input),
  acceptLicence: (outlet: Versioned) =>
    post<AdminFoodOutlet>(adminOutletUrl(outlet.id, "/licence/accept"), outlet.version),
  refuseLicence: (outlet: Versioned, reason: FoodLicenceRefusalReason) =>
    post<AdminFoodOutlet>(adminOutletUrl(outlet.id, "/licence/refuse"), outlet.version, { reason }),
};

const ownBusinesses = "/partner/food/businesses";

/**
 * Repository over /api/v1/partner/food. The server reads the caller's memberships on every request: a
 * business or an outlet outside them answers 404, exactly like an unknown one.
 */
export const foodPartnerApi = {
  listBusinesses: (signal?: AbortSignal) => get<PartnerFoodBusiness[]>(ownBusinesses, signal),
  /** Only for owners; the caller becomes the owner of the new business. */
  apply: (input: FoodApplicationInput) =>
    post<PartnerFoodBusiness>(ownBusinesses, undefined, input),
  listOutlets: (businessId: string, signal?: AbortSignal) =>
    get<FoodOutletListItem[]>(`${ownBusinesses}/${segment(businessId)}/outlets`, signal),
  /** Only for owners. */
  createOutlet: (businessId: string, input: FoodOutletInput) =>
    post<PartnerFoodOutlet>(`${ownBusinesses}/${segment(businessId)}/outlets`, undefined, input),
  ...outletApi<PartnerFoodOutlet>("/partner/food/outlets"),
  updateContact: (outlet: Versioned, input: FoodOutletContactInput) =>
    put<PartnerFoodOutlet>(
      `/partner/food/outlets/${segment(outlet.id)}/contact`,
      outlet.version,
      input,
    ),
  /** Replaces the whole list. Administrators have no such endpoint: they only see it. */
  setDeliveryArea: (outlet: Versioned, postalCodes: string[]) =>
    put<PartnerFoodOutlet>(
      `/partner/food/outlets/${segment(outlet.id)}/delivery-area`,
      outlet.version,
      { postalCodes },
    ),
  /** Always all three. Administrators only see them, too. */
  setOrderTerms: (outlet: Versioned, terms: FoodOrderTerms) =>
    put<PartnerFoodOutlet>(
      `/partner/food/outlets/${segment(outlet.id)}/order-terms`,
      outlet.version,
      terms,
    ),
  setCashTerms: (outlet: Versioned, terms: FoodCashTerms) =>
    put<PartnerFoodOutlet>(
      `/partner/food/outlets/${segment(outlet.id)}/cash-on-delivery`,
      outlet.version,
      terms,
    ),
};
