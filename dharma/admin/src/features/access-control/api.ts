import { apiClient } from "@/api/client";
import type { PagedResult } from "@/api/types";

import type { AdminUser, AdminUserQuery, RoleChange } from "./types";

/** Repository over /api/v1/admin/users (ADMIN only). */
export const accessControlApi = {
  async getUsers(query: AdminUserQuery, signal?: AbortSignal): Promise<PagedResult<AdminUser>> {
    const response = await apiClient.get<PagedResult<AdminUser>>("/admin/users", {
      params: {
        search: query.search || undefined,
        role: query.role || undefined,
        sort: query.sort,
        page: query.page,
        pageSize: query.pageSize,
      },
      signal,
    });
    return response.data;
  },

  /**
   * Assigns or removes one role. If-Match carries the version the admin saw, so a change made by
   * someone else in the meantime is refused (412) instead of being silently overwritten.
   */
  async changeRole({ user, roleCode, action }: RoleChange): Promise<AdminUser> {
    const url = `/admin/users/${encodeURIComponent(user.id)}/roles/${encodeURIComponent(roleCode)}`;
    const config = { headers: { "If-Match": `"${user.version}"` } };
    const response =
      action === "assign"
        ? await apiClient.put<AdminUser>(url, undefined, config)
        : await apiClient.delete<AdminUser>(url, config);
    return response.data;
  },
};
