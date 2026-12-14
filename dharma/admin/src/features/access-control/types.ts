/** Contracts of the role-management API (backend/src/Identity/Application/RoleManagement.cs). */

export interface AdminUser {
  id: string;
  displayName: string | null;
  /** Phone with the middle digits masked by the server, e.g. +91******3210. */
  maskedPhone: string;
  isActive: boolean;
  roles: string[];
  createdAtUtc: string;
  /** Version of the user's role set; sent back as If-Match on changes. */
  version: string;
}

export type AdminUserSortKey = "name" | "createdAt";

export interface AdminUserQuery {
  search?: string;
  role?: string;
  /** API sort value: "name", "-name", "createdAt" or "-createdAt" (default newest first). */
  sort: string;
  page: number;
  pageSize: number;
}

export interface RoleChange {
  user: AdminUser;
  roleCode: string;
  action: "assign" | "remove";
}
