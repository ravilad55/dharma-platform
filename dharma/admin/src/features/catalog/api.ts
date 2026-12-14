import { apiClient } from "@/api/client";
import type { PagedResult } from "@/api/types";

import type { ProductCategory, ProductQuery, ProductSummary } from "./types";

/**
 * Repository over the existing public catalog endpoints. These are customer-facing: they return only
 * active categories and only active, available products from active shops.
 */
export const catalogApi = {
  async getCategories(signal?: AbortSignal): Promise<ProductCategory[]> {
    const response = await apiClient.get<ProductCategory[]>("/product-categories", { signal });
    return response.data;
  },

  async getProducts(
    query: ProductQuery,
    signal?: AbortSignal,
  ): Promise<PagedResult<ProductSummary>> {
    const response = await apiClient.get<PagedResult<ProductSummary>>("/products", {
      params: {
        categoryId: query.categoryId || undefined,
        search: query.search || undefined,
        page: query.page,
        pageSize: query.pageSize,
      },
      signal,
    });
    return response.data;
  },
};
