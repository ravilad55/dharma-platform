import { AxiosError, AxiosHeaders, type AxiosResponse } from "axios";

import type { AdminCategory, AdminProduct } from "./types";

export function category(overrides: Partial<AdminCategory> = {}): AdminCategory {
  return {
    id: "cat-1",
    name: "Diyas",
    description: "Lamps",
    sortOrder: 1,
    isActive: true,
    productCount: 3,
    activeProductCount: 2,
    createdAtUtc: "2026-01-02T00:00:00Z",
    updatedAtUtc: "2026-02-03T00:00:00Z",
    version: "v1-100",
    ...overrides,
  };
}

export function product(overrides: Partial<AdminProduct> = {}): AdminProduct {
  return {
    id: "prod-1",
    shopId: "shop-1",
    shopName: "Lakshmi Stores",
    shopIsActive: true,
    categoryId: "cat-1",
    categoryName: "Diyas",
    categoryIsActive: true,
    name: "Clay diya",
    description: null,
    sku: "DIYA-1",
    price: 49.5,
    currency: "INR",
    imageUrl: null,
    isActive: true,
    isAvailable: true,
    approvalStatus: "approved",
    isCustomerVisible: true,
    createdAtUtc: "2026-01-02T00:00:00Z",
    updatedAtUtc: "2026-02-03T00:00:00Z",
    version: "v1-200",
    ...overrides,
  };
}

export function paged<T>(items: T[]) {
  return { items, page: 1, pageSize: 20, totalCount: items.length };
}

export function problem(status: number, code: string, errors?: Record<string, string[]>) {
  const config = { headers: new AxiosHeaders() };
  const response = {
    status,
    data: { code, errors, detail: "server detail must not be shown" },
    headers: {},
    config,
    statusText: "",
  } as AxiosResponse;
  return new AxiosError("Request failed", "ERR_BAD_REQUEST", config, {}, response);
}
