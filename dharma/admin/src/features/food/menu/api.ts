import { apiClient } from "@/api/client";
import { ifMatch } from "@/features/catalog/api";

import type { Versioned } from "../types";
import type {
  FoodMenu,
  MenuCategory,
  MenuCategoryInput,
  MenuHead,
  MenuItem,
  MenuItemInput,
  MenuPart,
} from "./types";

const segment = encodeURIComponent;

/** The menu of any outlet, to look at only (ADMIN). */
export async function getMenuAsAdmin(outletId: string, signal?: AbortSignal): Promise<FoodMenu> {
  const url = `/admin/food/outlets/${segment(outletId)}/menu`;
  return (await apiClient.get<FoodMenu>(url, { signal })).data;
}

/**
 * Repository over /api/v1/partner/food/outlets/{id}/menu. Each change names the version that the user
 * saw: of the menu, the category, the dish or what is sold out.
 */
export function partnerMenuApi(outletId: string) {
  const url = (path = "") => `/partner/food/outlets/${segment(outletId)}/menu${path}`;
  const category = (id: string) => url(`/categories/${segment(id)}`);
  const item = (id: string) => url(`/items/${segment(id)}`);
  return {
    get: async (signal?: AbortSignal) => (await apiClient.get<FoodMenu>(url(), { signal })).data,
    create: async () => (await apiClient.post<MenuHead>(url())).data,
    copyFrom: async (sourceOutletId: string, vegetarianConfirmed: boolean) =>
      (await apiClient.post<MenuHead>(url("/copy"), { sourceOutletId, vegetarianConfirmed })).data,
    publish: async (version: string) =>
      (await apiClient.post<MenuHead>(url("/publish"), undefined, ifMatch(version))).data,
    unpublish: async (version: string) =>
      (await apiClient.post<MenuHead>(url("/unpublish"), undefined, ifMatch(version))).data,
    orderCategories: async (version: string, ids: string[]) =>
      (await apiClient.put<MenuHead>(url("/category-order"), { ids }, ifMatch(version))).data,
    /** `version` is that of the menu. */
    orderItems: async (version: string, categoryId: string, ids: string[]) =>
      (
        await apiClient.put<MenuHead>(
          `${category(categoryId)}/item-order`,
          { ids },
          ifMatch(version),
        )
      ).data,

    addCategory: async (input: MenuCategoryInput) =>
      (await apiClient.post<MenuCategory>(url("/categories"), input)).data,
    updateCategory: async ({ id, version }: Versioned, input: MenuCategoryInput) =>
      (await apiClient.put<MenuCategory>(category(id), input, ifMatch(version))).data,
    deleteCategory: async ({ id, version }: Versioned) =>
      (await apiClient.delete<MenuHead>(category(id), ifMatch(version))).data,

    addItem: async (input: MenuItemInput) =>
      (await apiClient.post<MenuItem>(url("/items"), input)).data,
    updateItem: async ({ id, version }: Versioned, input: MenuItemInput) =>
      (await apiClient.put<MenuItem>(item(id), input, ifMatch(version))).data,
    deleteItem: async ({ id, version }: Versioned) =>
      (await apiClient.delete<MenuHead>(item(id), ifMatch(version))).data,
    setSoldOut: async (
      dish: Pick<MenuItem, "id" | "availabilityVersion">,
      target: MenuPart,
      id: string,
      soldOut: boolean,
    ) =>
      (
        await apiClient.put<MenuItem>(
          `${item(dish.id)}/availability`,
          { target, id, soldOut },
          ifMatch(dish.availabilityVersion),
        )
      ).data,

    setImage: async ({ id, version }: Versioned, file: File) => {
      const form = new FormData();
      form.append("file", file);
      const { headers } = ifMatch(version);
      const response = await apiClient.put<MenuItem>(`${item(id)}/image`, form, {
        // Let the browser set multipart/form-data with its boundary.
        headers: { ...headers, "Content-Type": undefined },
        timeout: 60_000,
      });
      return response.data;
    },
    removeImage: async ({ id, version }: Versioned) =>
      (await apiClient.delete<MenuItem>(`${item(id)}/image`, ifMatch(version))).data,
  };
}

export type PartnerMenuApi = ReturnType<typeof partnerMenuApi>;
