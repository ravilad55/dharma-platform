import type { AxiosResponse, InternalAxiosRequestConfig } from "axios";

import { apiClient } from "@/api/client";

import { categoryAdminApi, productAdminApi } from "./api";
import { category, product } from "./testData";
import type { ProductInput } from "./types";

const originalAdapter = apiClient.defaults.adapter;
afterEach(() => {
  apiClient.defaults.adapter = originalAdapter;
});

function capture(data: unknown = {}) {
  const requests: InternalAxiosRequestConfig[] = [];
  apiClient.defaults.adapter = (config) => {
    requests.push(config);
    return Promise.resolve({
      status: 200,
      data,
      headers: {},
      config,
      statusText: "",
    } as AxiosResponse);
  };
  return requests;
}

const input: ProductInput = {
  categoryId: "cat-1",
  name: "Clay diya",
  description: null,
  sku: "DIYA-1",
  price: 49.5,
  isAvailable: true,
  shopId: "someone-elses-shop",
};

describe("catalog repositories", () => {
  it("sends the category version as If-Match", async () => {
    const requests = capture(category());
    await categoryAdminApi.setActive(category(), false);
    expect(requests[0]?.method).toBe("post");
    expect(requests[0]?.url).toBe("/admin/product-categories/cat-1/deactivate");
    expect(requests[0]?.headers["If-Match"]).toBe('"v1-100"');
  });

  it("creates an owner's product under the shop route and never sends a shop id", async () => {
    const requests = capture(product());
    await productAdminApi.create({ kind: "shop", shopId: "shop-1" }, input);
    expect(requests[0]?.url).toBe("/partner/shops/shop-1/products");
    expect(JSON.parse(requests[0]?.data as string)).not.toHaveProperty("shopId");
  });

  it("lets administrators choose the shop of a new product", async () => {
    const requests = capture(product());
    await productAdminApi.create({ kind: "admin" }, { ...input, shopId: "shop-9" });
    expect(requests[0]?.url).toBe("/admin/products");
    expect(JSON.parse(requests[0]?.data as string)).toMatchObject({ shopId: "shop-9" });
  });

  it("edits with If-Match and without a shop id", async () => {
    const requests = capture(product());
    await productAdminApi.update({ kind: "shop", shopId: "shop-1" }, product(), input);
    expect(requests[0]?.method).toBe("put");
    expect(requests[0]?.url).toBe("/partner/shops/shop-1/products/prod-1");
    expect(requests[0]?.headers["If-Match"]).toBe('"v1-200"');
    expect(JSON.parse(requests[0]?.data as string)).not.toHaveProperty("shopId");
  });

  it("only sends a shop filter for administrators", async () => {
    const requests = capture({ items: [], page: 1, pageSize: 20, totalCount: 0 });
    const query = {
      status: "all",
      sort: "-updatedAt",
      page: 1,
      pageSize: 20,
      shopId: "shop-2",
    } as const;
    await productAdminApi.list({ kind: "shop", shopId: "shop-1" }, query);
    await productAdminApi.list({ kind: "admin" }, query);
    expect(requests[0]?.params).toMatchObject({ shopId: undefined });
    expect(requests[1]?.params).toMatchObject({ shopId: "shop-2" });
  });

  it("reviews through the admin route", async () => {
    const requests = capture(product());
    await productAdminApi.review(product(), "reject");
    expect(requests[0]?.url).toBe("/admin/products/prod-1/reject");
    expect(requests[0]?.headers["If-Match"]).toBe('"v1-200"');
  });

  it("uploads images as multipart form data with If-Match", async () => {
    const requests = capture(product());
    const file = new File([new Uint8Array([1])], "a.png", { type: "image/png" });
    await productAdminApi.setImage({ kind: "admin" }, product(), file);
    expect(requests[0]?.url).toBe("/admin/products/prod-1/image");
    expect(requests[0]?.data).toBeInstanceOf(FormData);
    expect((requests[0]?.data as FormData).get("file")).toBe(file);
    expect(requests[0]?.headers["If-Match"]).toBe('"v1-200"');
    expect(String(requests[0]?.headers["Content-Type"] ?? "")).not.toContain("application/json");
  });
});
