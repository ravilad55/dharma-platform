import type { AxiosResponse, InternalAxiosRequestConfig } from "axios";

import { apiClient } from "@/api/client";

import { fetchApiImage, productImageSource } from "./imageSource";

const originalAdapter = apiClient.defaults.adapter;
afterEach(() => {
  apiClient.defaults.adapter = originalAdapter;
});

describe("productImageSource", () => {
  it("classifies image values", () => {
    expect(productImageSource("/api/v1/admin/products/p/image?v=1")).toEqual({
      kind: "api",
      path: "/api/v1/admin/products/p/image?v=1",
    });
    expect(productImageSource("https://cdn.example/a.png")).toEqual({
      kind: "external",
      url: "https://cdn.example/a.png",
    });
    expect(productImageSource("catalog/marigold-flowers.png")).toEqual({ kind: "none" });
    expect(productImageSource("javascript:alert(1)")).toEqual({ kind: "none" });
    expect(productImageSource(null)).toEqual({ kind: "none" });
  });
});

describe("fetchApiImage", () => {
  it("requests the API path itself as a blob through the authenticated client", async () => {
    const requests: InternalAxiosRequestConfig[] = [];
    apiClient.defaults.adapter = (config) => {
      requests.push(config);
      return Promise.resolve({
        status: 200,
        data: new Blob([new Uint8Array([1])]),
        headers: {},
        config,
        statusText: "",
      } as AxiosResponse);
    };

    await fetchApiImage("/api/v1/admin/products/p/image?v=1");

    expect(requests[0]?.url).toBe("/api/v1/admin/products/p/image?v=1");
    expect(requests[0]?.baseURL).toBe(""); // not prefixed with /api/v1 a second time
    expect(requests[0]?.responseType).toBe("blob");
  });
});
