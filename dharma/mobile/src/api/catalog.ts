import api from "./client";

export type ProductCategory = { id: string; name: string; description?: string; sortOrder: number };
export type Product = { id: string; name: string; shortDescription?: string; price: number; currency: string; imageUrl?: string; category: ProductCategory; isAvailable: boolean; shopName: string };
/** Like {@link Product}; the description has another name here. */
export type ProductDetails = Omit<Product, "shortDescription" | "imageUrl"> & { description?: string | null; imageUrl?: string | null };
export type PagedProducts = { items: Product[]; page: number; pageSize: number; totalCount: number };

export async function getCategories(): Promise<ProductCategory[]> {
  return (await api.get<ProductCategory[]>("/product-categories")).data;
}

/** Answers 404 for a product that does not exist, is hidden or cannot be bought. */
export async function getProduct(productId: string): Promise<ProductDetails> {
  return (await api.get<ProductDetails>(`/products/${encodeURIComponent(productId)}`)).data;
}

export async function getProducts(params: { categoryId?: string; search?: string; page?: number; pageSize?: number }): Promise<PagedProducts> {
  return (await api.get<PagedProducts>("/products", { params: { page: 1, pageSize: 20, ...params } })).data;
}