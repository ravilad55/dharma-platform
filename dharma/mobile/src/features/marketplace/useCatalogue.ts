import { useQuery } from "@tanstack/react-query";

import { getCategories, getProducts } from "../../api/catalog";

const PRODUCT_COUNT = 50;

/** Categories and the first products of the catalogue, for Home and Categories. */
export function useCatalogue() {
  const categories = useQuery({ queryKey: ["product-categories"], queryFn: getCategories });
  const products = useQuery({ queryKey: ["products", "overview"], queryFn: () => getProducts({ pageSize: PRODUCT_COUNT }) });
  return { categories, products };
}

/** Opens a product. Only its id is passed on; the screen asks the API. */
export const productRoute = (productId: string) => ({ pathname: "/(protected)/samagri/[productId]" as const, params: { productId } });

/** Opens the product list for a category or a search. */
export const productListRoute = (params: { categoryId?: string; search?: string } = {}) => ({ pathname: "/(protected)/samagri" as const, params });
