import { useInfiniteQuery } from "@tanstack/react-query";

import { getProducts, type Product } from "../../api/catalog";
import { CATALOGUE_RETRY_DELAY } from "./useCatalogue";

/** The complete list for a category or a search. The API answers in pages; the next one is loaded when the customer gets to the end. */
export function useProductList({ categoryId, search }: { categoryId?: string; search: string }) {
  const term = search.trim() || undefined;
  const query = useInfiniteQuery({
    queryKey: ["products", "list", categoryId, term],
    queryFn: ({ pageParam }) => getProducts({ categoryId, search: term, page: pageParam }),
    retryDelay: CATALOGUE_RETRY_DELAY,
    initialPageParam: 1,
    getNextPageParam: (last) => (last.items.length > 0 && last.page * last.pageSize < last.totalCount ? last.page + 1 : undefined),
  });
  // The catalogue can change between two pages, so the same product can come twice.
  const products = [...new Map((query.data?.pages ?? []).flatMap((page) => page.items).map((product): [string, Product] => [product.id, product])).values()];
  return { query, products, totalCount: query.data?.pages.at(-1)?.totalCount ?? 0 };
}
