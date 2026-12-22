import { AxiosHeaders, type AxiosResponse, type InternalAxiosRequestConfig } from "axios";

import { apiClient } from "@/api/client";

import { orderApi } from "./api";
import { shopId } from "./testData";
import type { OrderScope } from "./types";

const originalAdapter = apiClient.defaults.adapter;
afterEach(() => {
  apiClient.defaults.adapter = originalAdapter;
});

/** The requests as they leave the client. */
function capture() {
  const requests: InternalAxiosRequestConfig[] = [];
  apiClient.defaults.adapter = (config) => {
    requests.push(config);
    return Promise.resolve({
      status: 200,
      data: {},
      headers: new AxiosHeaders(),
      config,
      statusText: "",
    } as AxiosResponse);
  };
  return requests;
}
const address = (request: InternalAxiosRequestConfig | undefined) => apiClient.getUri(request);

const admin: OrderScope = { kind: "admin" };
const shop: OrderScope = { kind: "shop", shopId };

describe("orderApi", () => {
  it("asks the administrators' endpoint with every filter", async () => {
    const requests = capture();
    await orderApi.list(admin, {
      search: "DRM",
      from: "2026-12-01T00:00:00+05:30",
      shopId,
      status: 3,
      page: 2,
      pageSize: 50,
    });
    const url = new URL(address(requests[0]), "http://portal.test");
    expect(url.pathname).toBe("/api/v1/admin/orders");
    // The plus sign of the offset must survive, or the server reads another time.
    expect(Object.fromEntries(url.searchParams)).toEqual({
      search: "DRM",
      from: "2026-12-01T00:00:00+05:30",
      shopId,
      status: "3",
      page: "2",
      pageSize: "50",
    });
  });

  it("asks an owner's own shop, never with a shop filter", async () => {
    const requests = capture();
    await orderApi.list(shop, { shopId: "other", page: 1, pageSize: 20 });
    expect(address(requests[0])).toBe(`/api/v1/partner/shops/${shopId}/orders?page=1&pageSize=20`);
  });

  it("asks for the summary without status and page", async () => {
    const requests = capture();
    await orderApi.summary(shop, { search: "DRM" });
    expect(address(requests[0])).toBe(`/api/v1/partner/shops/${shopId}/orders/summary?search=DRM`);
  });

  it("reads one order, and encodes ids so that a crafted one cannot reach another route", async () => {
    const requests = capture();
    await orderApi.get({ kind: "shop", shopId: "../x" }, "a/b");
    expect(requests[0]?.url).toBe("/partner/shops/..%2Fx/orders/a%2Fb");
  });

  it.each(["confirm", "start-processing", "ready", "dispatch", "deliver"] as const)(
    "sends %s with the version and the key, without a body",
    async (action) => {
      const requests = capture();
      await orderApi.act(shop, { id: "order-1", version: "o7" }, action, "key-1");
      expect(requests[0]?.method).toBe("post");
      expect(requests[0]?.url).toBe(`/partner/shops/${shopId}/orders/order-1/${action}`);
      expect(requests[0]?.headers.get("If-Match")).toBe('"o7"');
      expect(requests[0]?.headers.get("Idempotency-Key")).toBe("key-1");
      expect(requests[0]?.data).toBeUndefined();
    },
  );

  it("sends the reason and note of a cancellation", async () => {
    const requests = capture();
    const body = { reason: "out_of_stock", note: null } as const;
    await orderApi.act(admin, { id: "order-1", version: "o1" }, "cancel", "key-1", body);
    expect(requests[0]?.url).toBe("/admin/orders/order-1/cancel");
    expect(JSON.parse(requests[0]?.data as string)).toEqual(body);
  });
});
