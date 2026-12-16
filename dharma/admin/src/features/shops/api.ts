import { apiClient } from "@/api/client";
import type { PagedResult } from "@/api/types";
import { ifMatch } from "@/features/catalog/api";

import type {
  CreateShopInput,
  ShopDeactivationInput,
  ShopDetail,
  ShopListItem,
  ShopListQuery,
  ShopOwnershipInput,
  ShopProfileInput,
  ShopView,
} from "./types";

/** The shop a change applies to, with the version the administrator saw. */
export type VersionedShop = Pick<ShopDetail, "id" | "version">;

function shopUrl(id: string, action = ""): string {
  return `/admin/shops/${encodeURIComponent(id)}${action}`;
}

/**
 * Repository over /api/v1/admin/shops (ADMIN only). Every change except create sends If-Match, so
 * a change made by another administrator in the meantime is refused (412) instead of overwritten.
 */
export const shopAdminApi = {
  async list(query: ShopListQuery, signal?: AbortSignal): Promise<PagedResult<ShopListItem>> {
    const response = await apiClient.get<PagedResult<ShopListItem>>("/admin/shops", {
      params: {
        search: query.search || undefined,
        operatedBy: query.operatedBy || undefined,
        status: query.status,
        sortBy: query.sortBy,
        sortDirection: query.sortDirection,
        page: query.page,
        pageSize: query.pageSize,
      },
      signal,
    });
    return response.data;
  },

  async get(id: string, signal?: AbortSignal): Promise<ShopView> {
    const response = await apiClient.get<ShopView>(shopUrl(id), { signal });
    return response.data;
  },

  async create(input: CreateShopInput): Promise<ShopDetail> {
    const response = await apiClient.post<ShopDetail>("/admin/shops", input);
    return response.data;
  },

  async update(shop: VersionedShop, input: ShopProfileInput): Promise<ShopDetail> {
    const response = await apiClient.put<ShopDetail>(
      shopUrl(shop.id),
      input,
      ifMatch(shop.version),
    );
    return response.data;
  },

  /** The server records the fixed reason admin_activated and checks a partner shop's owner again. */
  async activate(shop: VersionedShop): Promise<ShopDetail> {
    const response = await apiClient.post<ShopDetail>(
      shopUrl(shop.id, "/activate"),
      undefined,
      ifMatch(shop.version),
    );
    return response.data;
  },

  async deactivate(shop: VersionedShop, input: ShopDeactivationInput): Promise<ShopDetail> {
    const response = await apiClient.post<ShopDetail>(
      shopUrl(shop.id, "/deactivate"),
      input,
      ifMatch(shop.version),
    );
    return response.data;
  },

  /** Transfers and conversions both ways. The server decides what the change means and allows it. */
  async changeOwnership(shop: VersionedShop, input: ShopOwnershipInput): Promise<ShopDetail> {
    const response = await apiClient.put<ShopDetail>(
      shopUrl(shop.id, "/ownership"),
      input,
      ifMatch(shop.version),
    );
    return response.data;
  },
};
