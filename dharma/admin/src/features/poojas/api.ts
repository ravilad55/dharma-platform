import { apiClient } from "@/api/client";
import type { PagedResult } from "@/api/types";
import { ifMatch } from "@/features/catalog/api";

import type {
  AdminPooja,
  PoojaCategory,
  PoojaCategoryInput,
  PoojaContentInput,
  PoojaEvent,
  PoojaListItem,
  PoojaQuery,
  PoojaRevision,
} from "./types";

const base = "/admin/poojas";
const categories = "/admin/pooja-categories";
const poojaUrl = (id: string, action = "") => `${base}/${encodeURIComponent(id)}${action}`;
const categoryUrl = (id: string, action = "") => `${categories}/${encodeURIComponent(id)}${action}`;

async function get<T>(url: string, signal?: AbortSignal, params?: object): Promise<T> {
  return (await apiClient.get<T>(url, { signal, params })).data;
}

type Versioned = Pick<AdminPooja, "id" | "version">;

async function step(pooja: Versioned, action: string, body?: object): Promise<AdminPooja> {
  return (
    await apiClient.post<AdminPooja>(poojaUrl(pooja.id, action), body, ifMatch(pooja.version))
  ).data;
}

/** Repository over /api/v1/admin/poojas (ADMIN; decisions also need CONTENT_APPROVER). */
export const poojaApi = {
  list: (query: PoojaQuery, signal?: AbortSignal) =>
    get<PagedResult<PoojaListItem>>(base, signal, {
      search: query.search || undefined,
      categoryId: query.categoryId || undefined,
      status: query.status || undefined,
      page: query.page,
      pageSize: query.pageSize,
    }),
  get: (id: string, signal?: AbortSignal) => get<AdminPooja>(poojaUrl(id), signal),
  listRevisions: (id: string, signal?: AbortSignal) =>
    get<PoojaRevision[]>(poojaUrl(id, "/revisions"), signal),
  listHistory: (id: string, signal?: AbortSignal) =>
    get<PoojaEvent[]>(poojaUrl(id, "/history"), signal),

  create: async (input: PoojaContentInput) => (await apiClient.post<AdminPooja>(base, input)).data,
  updateDraft: async (pooja: Versioned, input: PoojaContentInput) =>
    (await apiClient.put<AdminPooja>(poojaUrl(pooja.id, "/draft"), input, ifMatch(pooja.version)))
      .data,
  startRevision: (pooja: Versioned) => step(pooja, "/revisions"),
  submit: (pooja: Versioned) => step(pooja, "/submit"),
  withdraw: (pooja: Versioned) => step(pooja, "/withdraw"),

  approve: (pooja: Versioned) => step(pooja, "/approve"),
  reject: (pooja: Versioned, note: string | null) => step(pooja, "/reject", { note }),
  /** Names the revision that was looked at, so that no other one can go out. */
  publish: (pooja: Versioned, revisionNumber: number) =>
    step(pooja, "/publish", { revisionNumber }),
  unpublish: (pooja: Versioned, note: string | null) => step(pooja, "/unpublish", { note }),
  archive: (pooja: Versioned, note: string | null) => step(pooja, "/archive", { note }),
};

/** Repository over /api/v1/admin/pooja-categories (reading: ADMIN; changes also need CONTENT_APPROVER). */
export const poojaCategoryApi = {
  list: (signal?: AbortSignal) => get<PoojaCategory[]>(categories, signal),
  create: async (input: PoojaCategoryInput) =>
    (await apiClient.post<PoojaCategory>(categories, input)).data,
  update: async (category: PoojaCategory, input: PoojaCategoryInput) =>
    (await apiClient.put<PoojaCategory>(categoryUrl(category.id), input, ifMatch(category.version)))
      .data,
  setActive: async (category: PoojaCategory, active: boolean) =>
    (
      await apiClient.post<PoojaCategory>(
        categoryUrl(category.id, active ? "/activate" : "/deactivate"),
        undefined,
        ifMatch(category.version),
      )
    ).data,
};
