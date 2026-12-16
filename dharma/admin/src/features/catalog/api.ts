import { apiClient } from "@/api/client";
import type { PagedResult } from "@/api/types";

import type {
  AdminCategory,
  AdminProduct,
  AdminShop,
  CategoryInput,
  CategoryQuery,
  OwnedShop,
  ProductCategory,
  ProductInput,
  ProductQuery,
  ProductReviewDecision,
  ProductScope,
} from "./types";

/** If-Match with the version the user saw, so a change made meanwhile is refused (412). */
export function ifMatch(version: string) {
  return { headers: { "If-Match": `"${version}"` } };
}

function productsBase(scope: ProductScope): string {
  return scope.kind === "admin"
    ? "/admin/products"
    : `/partner/shops/${encodeURIComponent(scope.shopId)}/products`;
}

function productUrl(scope: ProductScope, productId: string, suffix = ""): string {
  return `${productsBase(scope)}/${encodeURIComponent(productId)}${suffix}`;
}

/** Repository over /api/v1/admin/product-categories (ADMIN only). */
export const categoryAdminApi = {
  async list(query: CategoryQuery, signal?: AbortSignal): Promise<PagedResult<AdminCategory>> {
    const response = await apiClient.get<PagedResult<AdminCategory>>("/admin/product-categories", {
      params: {
        search: query.search || undefined,
        status: query.status,
        sort: query.sort,
        page: query.page,
        pageSize: query.pageSize,
      },
      signal,
    });
    return response.data;
  },

  async create(input: CategoryInput): Promise<AdminCategory> {
    const response = await apiClient.post<AdminCategory>("/admin/product-categories", input);
    return response.data;
  },

  async update(category: AdminCategory, input: CategoryInput): Promise<AdminCategory> {
    const response = await apiClient.put<AdminCategory>(
      `/admin/product-categories/${encodeURIComponent(category.id)}`,
      input,
      ifMatch(category.version),
    );
    return response.data;
  },

  async setActive(category: AdminCategory, active: boolean): Promise<AdminCategory> {
    const response = await apiClient.post<AdminCategory>(
      `/admin/product-categories/${encodeURIComponent(category.id)}/${active ? "activate" : "deactivate"}`,
      undefined,
      ifMatch(category.version),
    );
    return response.data;
  },
};

/** Repository over the admin and shop-owner product endpoints, chosen by scope. */
export const productAdminApi = {
  async list(
    scope: ProductScope,
    query: ProductQuery,
    signal?: AbortSignal,
  ): Promise<PagedResult<AdminProduct>> {
    const response = await apiClient.get<PagedResult<AdminProduct>>(productsBase(scope), {
      params: {
        search: query.search || undefined,
        shopId: scope.kind === "admin" ? query.shopId || undefined : undefined,
        categoryId: query.categoryId || undefined,
        status: query.status,
        approval: query.approval || undefined,
        sort: query.sort,
        page: query.page,
        pageSize: query.pageSize,
      },
      signal,
    });
    return response.data;
  },

  async create(scope: ProductScope, input: ProductInput): Promise<AdminProduct> {
    // A shop owner's product always goes to the shop in the route; no shop id is sent.
    const body = scope.kind === "admin" ? input : { ...input, shopId: undefined };
    const response = await apiClient.post<AdminProduct>(productsBase(scope), body);
    return response.data;
  },

  async update(
    scope: ProductScope,
    product: AdminProduct,
    input: ProductInput,
  ): Promise<AdminProduct> {
    // A product never changes shop; the shop id is not sent on edits.
    const body = { ...input, shopId: undefined };
    const response = await apiClient.put<AdminProduct>(
      productUrl(scope, product.id),
      body,
      ifMatch(product.version),
    );
    return response.data;
  },

  async setActive(
    scope: ProductScope,
    product: AdminProduct,
    active: boolean,
  ): Promise<AdminProduct> {
    const response = await apiClient.post<AdminProduct>(
      productUrl(scope, product.id, active ? "/activate" : "/deactivate"),
      undefined,
      ifMatch(product.version),
    );
    return response.data;
  },

  /** Approve or reject. ADMIN only; the server refuses shop owners (403 review_forbidden). */
  async review(product: AdminProduct, decision: ProductReviewDecision): Promise<AdminProduct> {
    const response = await apiClient.post<AdminProduct>(
      productUrl({ kind: "admin" }, product.id, `/${decision}`),
      undefined,
      ifMatch(product.version),
    );
    return response.data;
  },

  async setImage(scope: ProductScope, product: AdminProduct, file: File): Promise<AdminProduct> {
    const form = new FormData();
    form.append("file", file);
    const config = ifMatch(product.version);
    const response = await apiClient.put<AdminProduct>(
      productUrl(scope, product.id, "/image"),
      form,
      {
        // Let the browser set multipart/form-data with its boundary.
        headers: { ...config.headers, "Content-Type": undefined },
        timeout: 60_000,
      },
    );
    return response.data;
  },

  async removeImage(scope: ProductScope, product: AdminProduct): Promise<AdminProduct> {
    const response = await apiClient.delete<AdminProduct>(
      productUrl(scope, product.id, "/image"),
      ifMatch(product.version),
    );
    return response.data;
  },

  /** Active categories to choose from when creating or editing a product. */
  async categoryOptions(scope: ProductScope, signal?: AbortSignal): Promise<ProductCategory[]> {
    if (scope.kind === "shop") {
      const response = await apiClient.get<ProductCategory[]>(
        `/partner/shops/${encodeURIComponent(scope.shopId)}/product-categories`,
        { signal },
      );
      return response.data;
    }
    const page = await categoryAdminApi.list(
      { status: "active", sort: "sortOrder", page: 1, pageSize: 100 },
      signal,
    );
    return page.items.map(({ id, name, description, sortOrder }) => ({
      id,
      name,
      description,
      sortOrder,
    }));
  },
};

/** Shops to choose from: every shop for administrators, the caller's own shops for owners. */
export const shopApi = {
  /** First 100 shops by name (ADMIN only). */
  async listAll(signal?: AbortSignal): Promise<AdminShop[]> {
    const response = await apiClient.get<PagedResult<AdminShop>>("/admin/shops", {
      params: { page: 1, pageSize: 100 },
      signal,
    });
    return response.data.items;
  },

  async listOwned(signal?: AbortSignal): Promise<OwnedShop[]> {
    const response = await apiClient.get<OwnedShop[]>("/partner/shops", { signal });
    return response.data;
  },
};
