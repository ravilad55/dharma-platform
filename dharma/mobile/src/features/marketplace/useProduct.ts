import { useQuery } from "@tanstack/react-query";

import { getProduct, getProducts } from "../../api/catalog";
import { getErrorStatus } from "../../api/errors";

const RELATED_COUNT = 8;

/**
 * One product from the API, always asked for again when its screen opens. The API answers 404 for a product that does not exist, and also for
 * one that is hidden or cannot be bought; it does not say which.
 */
export function useProduct(productId: string) {
  const query = useQuery({
    queryKey: ["product", productId],
    queryFn: () => getProduct(productId),
    // Asking again helps after a network or server failure, not after a refusal.
    retry: (failures, error) => failures < 1 && (getErrorStatus(error) ?? 500) >= 500,
  });
  // 404 also counts if an earlier answer is still in the cache.
  const missing = getErrorStatus(query.error) === 404;
  return { query, missing, product: missing ? undefined : query.data };
}

/** Other products of the same category, in the order of the catalogue. This is not a recommendation. */
export function useCategoryProducts(categoryId: string | undefined, exceptProductId: string) {
  const query = useQuery({
    queryKey: ["products", "category", categoryId],
    queryFn: () => getProducts({ categoryId, pageSize: RELATED_COUNT + 1 }),
    enabled: Boolean(categoryId),
  });
  return (query.data?.items ?? []).filter((product) => product.id !== exceptProductId).slice(0, RELATED_COUNT);
}
