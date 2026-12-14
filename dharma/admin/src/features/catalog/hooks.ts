import { keepPreviousData, useQuery } from "@tanstack/react-query";

import { catalogApi } from "./api";
import type { ProductQuery } from "./types";

export const catalogKeys = {
  categories: ["catalog", "categories"] as const,
  products: (query: ProductQuery) => ["catalog", "products", query] as const,
};

export function useProductCategories() {
  return useQuery({
    queryKey: catalogKeys.categories,
    queryFn: ({ signal }) => catalogApi.getCategories(signal),
    staleTime: 5 * 60_000,
  });
}

export function useProducts(query: ProductQuery) {
  return useQuery({
    queryKey: catalogKeys.products(query),
    queryFn: ({ signal }) => catalogApi.getProducts(query, signal),
    placeholderData: keepPreviousData,
  });
}
