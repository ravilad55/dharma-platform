import { useQuery } from "@tanstack/react-query";

import { getCategories, getProducts } from "../../api/catalog";

const PRODUCT_COUNT = 50;
/** Repeats a failed request quickly, so that a customer without a connection sees "Try Again" after seconds. */
export const CATALOGUE_RETRY_DELAY = 700;

/** Categories and the first products of the catalogue, for Home and Categories. */
export function useCatalogue() {
  const categories = useQuery({ queryKey: ["product-categories"], queryFn: getCategories, retryDelay: CATALOGUE_RETRY_DELAY });
  const products = useQuery({ queryKey: ["products", "overview"], queryFn: () => getProducts({ pageSize: PRODUCT_COUNT }), retryDelay: CATALOGUE_RETRY_DELAY });
  return { categories, products };
}

/** Opens a product. Only its id is passed on; the screen asks the API. */
export const productRoute = (productId: string) => ({ pathname: "/(protected)/samagri/[productId]" as const, params: { productId } });

/** Opens the product list for a category or a search. */
export const productListRoute = (params: { categoryId?: string; search?: string } = {}) => ({ pathname: "/(protected)/samagri" as const, params });
