import { apiClient } from "@/api/client";
import type { PagedResult } from "@/api/types";
import { ifMatch } from "@/features/catalog/api";

import type {
  AdminPandit,
  CheckResult,
  DeactivationReason,
  OwnPandit,
  PanditListItem,
  PanditMember,
  PanditProfileInput,
  PanditQuery,
  ReasonInput,
  RejectionReason,
  RevocationReason,
  VerificationStep,
} from "./types";

const base = "/admin/pandits";
const panditUrl = (id: string, action = "") => `${base}/${encodeURIComponent(id)}${action}`;
const memberUrl = (panditId: string, member: Pick<PanditMember, "id">, action: string) =>
  panditUrl(panditId, `/members/${encodeURIComponent(member.id)}/${action}`);

async function get<T>(url: string, signal?: AbortSignal, params?: object): Promise<T> {
  return (await apiClient.get<T>(url, { signal, params })).data;
}

async function post<T>(url: string, version: string, body?: object): Promise<T> {
  return (await apiClient.post<T>(url, body, ifMatch(version))).data;
}

type Versioned = Pick<AdminPandit, "id" | "version">;
type WithProvider = Pick<AdminPandit, "id" | "provider">;

/** Repository over /api/v1/admin/pandits (ADMIN only). */
export const panditAdminApi = {
  list: (query: PanditQuery, signal?: AbortSignal) =>
    get<PagedResult<PanditListItem>>(base, signal, {
      search: query.search || undefined,
      providerStatus: query.providerStatus || undefined,
      verificationStatus: query.verificationStatus || undefined,
      page: query.page,
      pageSize: query.pageSize,
    }),
  get: (id: string, signal?: AbortSignal) => get<AdminPandit>(panditUrl(id), signal),
  /** The same key with the same input returns the Pandit of the first request instead of a second one. */
  create: async (input: PanditProfileInput, key: string) =>
    (await apiClient.post<AdminPandit>(base, input, { headers: { "Idempotency-Key": key } })).data,
  updateProfile: async (pandit: Versioned, input: PanditProfileInput) =>
    (
      await apiClient.put<AdminPandit>(
        panditUrl(pandit.id, "/profile"),
        input,
        ifMatch(pandit.version),
      )
    ).data,

  listVerifications: (id: string, signal?: AbortSignal) =>
    get<VerificationStep[]>(panditUrl(id, "/verifications"), signal),
  verify: (pandit: Versioned, input: { checks: CheckResult[]; note: string | null }) =>
    post<AdminPandit>(panditUrl(pandit.id, "/verification/verify"), pandit.version, input),
  reject: (pandit: Versioned, input: ReasonInput<RejectionReason> & { checks: CheckResult[] }) =>
    post<AdminPandit>(panditUrl(pandit.id, "/verification/reject"), pandit.version, input),
  revokeVerification: (pandit: Versioned, input: ReasonInput<RevocationReason>) =>
    post<AdminPandit>(panditUrl(pandit.id, "/verification/revoke"), pandit.version, input),
  reopen: (pandit: Versioned) =>
    post<AdminPandit>(panditUrl(pandit.id, "/verification/reopen"), pandit.version),

  activate: ({ id, provider }: WithProvider) =>
    post<AdminPandit>(panditUrl(id, "/activate"), provider.version),
  deactivate: ({ id, provider }: WithProvider, input: ReasonInput<DeactivationReason>) =>
    post<AdminPandit>(panditUrl(id, "/deactivate"), provider.version, input),

  listMembers: (id: string, signal?: AbortSignal) =>
    get<PanditMember[]>(panditUrl(id, "/members"), signal),
  linkAccount: async (panditId: string, userId: string) =>
    (await apiClient.post<PanditMember>(panditUrl(panditId, "/members"), { userId })).data,
  revokeMember: (panditId: string, member: PanditMember) =>
    post<PanditMember>(memberUrl(panditId, member, "revoke"), member.version),
  restoreMember: (panditId: string, member: PanditMember) =>
    post<PanditMember>(memberUrl(panditId, member, "restore"), member.version),
  /** Revokes this membership and links the other account in one step. */
  replaceAccount: (panditId: string, member: PanditMember, userId: string) =>
    post<{ previous: PanditMember; current: PanditMember }>(
      memberUrl(panditId, member, "replace"),
      member.version,
      { userId },
    ),
};

/** Repository over /api/v1/partner/pandits: the own profiles, read only. */
export const panditPartnerApi = {
  listOwn: (signal?: AbortSignal) => get<OwnPandit[]>("/partner/pandits", signal),
};
