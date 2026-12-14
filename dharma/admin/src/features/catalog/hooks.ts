import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";

import { categoryAdminApi, productAdminApi, shopApi } from "./api";
import type {
  AdminCategory,
  AdminProduct,
  CategoryInput,
  CategoryQuery,
  ProductInput,
  ProductQuery,
  ProductReviewDecision,
  ProductScope,
} from "./types";

export const catalogKeys = {
  root: ["catalog"] as const,
  categoriesRoot: ["catalog", "categories"] as const,
  categories: (query: CategoryQuery) => ["catalog", "categories", query] as const,
  productsRoot: ["catalog", "products"] as const,
  products: (scope: ProductScope, query: ProductQuery) =>
    ["catalog", "products", scope, query] as const,
  categoryOptions: (scope: ProductScope) => ["catalog", "category-options", scope] as const,
  allShops: ["catalog", "shops", "all"] as const,
  ownedShops: ["catalog", "shops", "owned"] as const,
};

export function useAdminCategories(query: CategoryQuery) {
  return useQuery({
    queryKey: catalogKeys.categories(query),
    queryFn: ({ signal }) => categoryAdminApi.list(query, signal),
    placeholderData: keepPreviousData,
  });
}

/**
 * Category and product data depend on each other (counts, category names, visibility), so any
 * catalog change refreshes all of it, whether it succeeded or not (e.g. a 412 shows the latest).
 */
function useCatalogMutation<TVariables, TResult extends AdminCategory | AdminProduct>(
  mutationFn: (variables: TVariables) => Promise<TResult>,
) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn,
    onSettled: () => queryClient.invalidateQueries({ queryKey: catalogKeys.root }),
  });
}

export function useSaveCategory() {
  return useCatalogMutation(
    ({ category, input }: { category: AdminCategory | null; input: CategoryInput }) =>
      category ? categoryAdminApi.update(category, input) : categoryAdminApi.create(input),
  );
}

export function useSetCategoryActive() {
  return useCatalogMutation(({ category, active }: { category: AdminCategory; active: boolean }) =>
    categoryAdminApi.setActive(category, active),
  );
}

export function useProductList(scope: ProductScope, query: ProductQuery) {
  return useQuery({
    queryKey: catalogKeys.products(scope, query),
    queryFn: ({ signal }) => productAdminApi.list(scope, query, signal),
    placeholderData: keepPreviousData,
  });
}

export function useCategoryOptions(scope: ProductScope) {
  return useQuery({
    queryKey: catalogKeys.categoryOptions(scope),
    queryFn: ({ signal }) => productAdminApi.categoryOptions(scope, signal),
    staleTime: 60_000,
  });
}

export function useAllShops(enabled: boolean) {
  return useQuery({
    queryKey: catalogKeys.allShops,
    queryFn: ({ signal }) => shopApi.listAll(signal),
    staleTime: 60_000,
    enabled,
  });
}

export function useOwnedShops() {
  return useQuery({
    queryKey: catalogKeys.ownedShops,
    queryFn: ({ signal }) => shopApi.listOwned(signal),
    staleTime: 60_000,
  });
}

export function useSaveProduct(scope: ProductScope) {
  return useCatalogMutation(
    ({ product, input }: { product: AdminProduct | null; input: ProductInput }) =>
      product
        ? productAdminApi.update(scope, product, input)
        : productAdminApi.create(scope, input),
  );
}

export type ProductAction =
  | { kind: "activate" | "deactivate"; product: AdminProduct }
  | { kind: ProductReviewDecision; product: AdminProduct }
  | { kind: "removeImage"; product: AdminProduct };

export function useProductAction(scope: ProductScope) {
  return useCatalogMutation((action: ProductAction) => {
    switch (action.kind) {
      case "activate":
      case "deactivate":
        return productAdminApi.setActive(scope, action.product, action.kind === "activate");
      case "approve":
      case "reject":
        return productAdminApi.review(action.product, action.kind);
      case "removeImage":
        return productAdminApi.removeImage(scope, action.product);
    }
  });
}

export function useUploadProductImage(scope: ProductScope) {
  return useCatalogMutation(({ product, file }: { product: AdminProduct; file: File }) =>
    productAdminApi.setImage(scope, product, file),
  );
}
