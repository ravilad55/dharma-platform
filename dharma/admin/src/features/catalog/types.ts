/**
 * Contracts of the catalog administration API (backend/src/PoojaSamagri/Application:
 * CategoryAdministration.cs, ProductAdministration.cs, ShopAccessContracts.cs).
 */

/** An active category as offered for selection (customer catalog shape). */
export interface ProductCategory {
  id: string;
  name: string;
  description: string | null;
  sortOrder: number;
}

export interface AdminCategory {
  id: string;
  name: string;
  description: string | null;
  sortOrder: number;
  isActive: boolean;
  productCount: number;
  activeProductCount: number;
  createdAtUtc: string;
  updatedAtUtc: string;
  /** Sent back as If-Match on changes. */
  version: string;
}

export type StatusFilter = "all" | "active" | "inactive";
export type CategorySortKey = "sortOrder" | "name" | "updatedAt";

export interface CategoryQuery {
  search?: string;
  status: StatusFilter;
  /** API sort value: "sortOrder", "name", "-name" or "-updatedAt". */
  sort: string;
  page: number;
  pageSize: number;
}

export interface CategoryInput {
  name: string;
  description: string | null;
  sortOrder: number;
}

export type ApprovalStatus = "pending_review" | "approved" | "rejected";

export interface AdminProduct {
  id: string;
  shopId: string;
  shopName: string;
  shopIsActive: boolean;
  categoryId: string;
  categoryName: string;
  categoryIsActive: boolean;
  name: string;
  description: string | null;
  sku: string;
  price: number;
  currency: string;
  imageUrl: string | null;
  isActive: boolean;
  isAvailable: boolean;
  approvalStatus: ApprovalStatus;
  /** Active, available, approved, in an active category and an active shop. */
  isCustomerVisible: boolean;
  createdAtUtc: string;
  updatedAtUtc: string;
  version: string;
}

export type ProductSortKey = "updatedAt" | "name" | "price" | "sku";

export interface ProductQuery {
  search?: string;
  /** Administrators only; a shop owner's list is always their shop. */
  shopId?: string;
  categoryId?: string;
  status: StatusFilter;
  approval?: ApprovalStatus | "";
  /** API sort value: "-updatedAt", "name", "-name", "price", "-price" or "sku". */
  sort: string;
  page: number;
  pageSize: number;
}

export interface ProductInput {
  categoryId: string;
  name: string;
  description: string | null;
  sku: string;
  price: number;
  isAvailable: boolean;
  /** Required when an administrator creates a product; ignored for shop owners. */
  shopId?: string;
}

export interface AdminShop {
  id: string;
  name: string;
  /** Null for a Dharma-operated shop, which has no owner. */
  ownerUserId: string | null;
  isActive: boolean;
}

export interface OwnedShop {
  id: string;
  name: string;
  isActive: boolean;
}

/**
 * Whose products are managed: every shop (ADMIN) or one shop the signed-in owner owns (POOJA_SHOP).
 * The server checks ownership on every call; this only chooses the endpoints.
 */
export type ProductScope = { kind: "admin" } | { kind: "shop"; shopId: string };

export type ProductReviewDecision = "approve" | "reject";
