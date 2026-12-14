/** Contracts of the existing catalog API (backend/src/PoojaSamagri/Application/CatalogContracts.cs). */

export interface ProductCategory {
  id: string;
  name: string;
  description: string | null;
  sortOrder: number;
}

export interface ProductSummary {
  id: string;
  name: string;
  shortDescription: string | null;
  price: number;
  currency: string;
  imageUrl: string | null;
  category: ProductCategory;
  isAvailable: boolean;
  shopName: string;
}

export interface ProductQuery {
  categoryId?: string;
  search?: string;
  page: number;
  pageSize: number;
}
