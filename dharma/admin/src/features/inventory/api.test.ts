import {
  AxiosError,
  AxiosHeaders,
  type AxiosResponse,
  type InternalAxiosRequestConfig,
} from "axios";

import { apiClient, refreshClient } from "@/api/client";
import { getErrorMessage } from "@/api/errors";
import { onSessionExpired, setSessionTokens } from "@/features/auth/session";

import { inventoryApi, inventoryUrl } from "./api";
import { inventoryItem, movementPage, notConfiguredItem } from "./testData";

const originalAdapter = apiClient.defaults.adapter;
const originalRefreshAdapter = refreshClient.defaults.adapter;
afterEach(() => {
  apiClient.defaults.adapter = originalAdapter;
  refreshClient.defaults.adapter = originalRefreshAdapter;
});

function capture(data: unknown, headers: Record<string, string> = {}) {
  const requests: InternalAxiosRequestConfig[] = [];
  apiClient.defaults.adapter = (config) => {
    requests.push(config);
    return Promise.resolve({
      status: 200,
      data,
      headers: new AxiosHeaders(headers),
      config,
      statusText: "",
    } as AxiosResponse);
  };
  return requests;
}

function fail(status: number, data: unknown) {
  return (config: InternalAxiosRequestConfig) =>
    Promise.reject(
      new AxiosError(`HTTP ${status}`, "ERR_BAD_REQUEST", config, {}, {
        status,
        data,
        headers: {},
        config,
        statusText: "",
      } as AxiosResponse),
    );
}

const admin = { kind: "admin" } as const;
const owner = { kind: "shop", shopId: "shop-1" } as const;

describe("inventoryUrl", () => {
  it("uses the administrators' route without a shop, and the owner's route with the scope's shop", () => {
    expect(inventoryUrl(admin, "prod-1")).toBe("/admin/inventory/prod-1");
    expect(inventoryUrl(admin, "prod-1", "/movements")).toBe("/admin/inventory/prod-1/movements");
    expect(inventoryUrl(owner, "prod-1")).toBe("/partner/shops/shop-1/inventory/prod-1");
    expect(inventoryUrl(owner, "prod-1", "/movements")).toBe(
      "/partner/shops/shop-1/inventory/prod-1/movements",
    );
  });

  it("encodes ids, so a crafted value cannot reach another route", () => {
    expect(inventoryUrl({ kind: "shop", shopId: "../shop-2" }, "a/b")).toBe(
      "/partner/shops/..%2Fshop-2/inventory/a%2Fb",
    );
  });
});

describe("inventoryApi.get", () => {
  it("reads an administrator's product and keeps the ETag the server sent", async () => {
    const item = inventoryItem();
    const requests = capture(item, { ETag: '"v1-from-header"' });

    await expect(inventoryApi.get(admin, "prod-1")).resolves.toEqual({
      item,
      etag: '"v1-from-header"',
    });
    expect(requests[0]?.method).toBe("get");
    expect(requests[0]?.url).toBe("/admin/inventory/prod-1");
  });

  it("reads an owner's product through the shop route", async () => {
    const requests = capture(inventoryItem());
    await inventoryApi.get(owner, "prod-1");
    expect(requests[0]?.url).toBe("/partner/shops/shop-1/inventory/prod-1");
  });

  it("falls back to the version when the ETag header cannot be read", async () => {
    capture(inventoryItem({ version: "v1-42" }));
    await expect(inventoryApi.get(admin, "prod-1")).resolves.toMatchObject({ etag: '"v1-42"' });
  });

  it("has no ETag for a product without opening stock", async () => {
    const item = notConfiguredItem();
    capture(item);
    await expect(inventoryApi.get(admin, "prod-1")).resolves.toEqual({ item, etag: null });
  });

  it("reports the server's error codes through the shared messages", async () => {
    apiClient.defaults.adapter = fail(404, { code: "shop_not_found" });
    const error = await inventoryApi.get(owner, "prod-1").catch((caught: unknown) => caught);
    expect(getErrorMessage(error)).toBe("The shop was not found or you do not manage it.");

    apiClient.defaults.adapter = fail(403, {});
    const forbidden = await inventoryApi.get(admin, "prod-1").catch((caught: unknown) => caught);
    expect(getErrorMessage(forbidden)).toBe("You do not have permission to perform this action.");
  });

  it("ends an expired session through the shared client", async () => {
    setSessionTokens({ accessToken: "old", refreshToken: "refresh", sessionId: "session-1" });
    const expired = vi.fn();
    const unsubscribe = onSessionExpired(expired);
    apiClient.defaults.adapter = fail(401, {});
    refreshClient.defaults.adapter = fail(401, {});

    await expect(inventoryApi.get(admin, "prod-1")).rejects.toBeInstanceOf(AxiosError);
    expect(expired).toHaveBeenCalledTimes(1);
    unsubscribe();
  });
});

describe("inventoryApi.listMovements", () => {
  it("sends only the filters that are set, with the server's names", async () => {
    const requests = capture(movementPage([]));
    await inventoryApi.listMovements(admin, "prod-1", { page: 1, pageSize: 20, types: [] });
    await inventoryApi.listMovements(owner, "prod-1", {
      page: 3,
      pageSize: 50,
      types: ["damage", "wastage"],
      from: "2026-12-01T00:00:00+05:30",
      to: "2026-12-16T00:00:00+05:30",
    });

    expect(requests[0]?.url).toBe("/admin/inventory/prod-1/movements");
    expect(requests[0]?.params).toEqual({
      type: undefined,
      from: undefined,
      to: undefined,
      includeReservations: undefined,
      page: 1,
      pageSize: 20,
    });
    expect(requests[1]?.url).toBe("/partner/shops/shop-1/inventory/prod-1/movements");
    expect(requests[1]?.params).toEqual({
      type: "damage,wastage",
      from: "2026-12-01T00:00:00+05:30",
      to: "2026-12-16T00:00:00+05:30",
      includeReservations: undefined,
      page: 3,
      pageSize: 50,
    });
  });

  it("asks for reservations only when they are wanted", async () => {
    setSessionTokens({ accessToken: "access", refreshToken: "refresh", sessionId: "session-1" });
    const requests = capture({ items: [], page: 1, pageSize: 20, totalCount: 0 });
    const query = { page: 1, pageSize: 20, types: [] };

    await inventoryApi.listMovements(admin, "prod-1", { ...query, includeReservations: true });
    await inventoryApi.listMovements(admin, "prod-1", { ...query, includeReservations: false });

    const sent = requests.map((request) => apiClient.getUri(request));
    expect(sent[0]).toContain("includeReservations=true");
    expect(sent[1]).not.toContain("includeReservations");
  });

  it("shows the inventory filter error without the server's text", async () => {
    apiClient.defaults.adapter = fail(400, {
      code: "inventory_query_invalid",
      detail: "server detail must not be shown",
    });
    const error = await inventoryApi
      .listMovements(admin, "prod-1", { page: 1, pageSize: 20, types: [] })
      .catch((caught: unknown) => caught);
    expect(getErrorMessage(error)).toBe("Please check the movement filters and try again.");
  });
});

describe("inventoryApi.sendStockChange", () => {
  const answer = {
    productId: "prod-1",
    shopId: "shop-1",
    onHand: 12,
    reserved: 0,
    available: 12,
    lowStockThreshold: null,
    updatedAtUtc: "2026-12-18T10:00:00+00:00",
    version: "v-body",
    movements: [],
  };

  it("posts opening stock with the Idempotency-Key, JSON numbers and no If-Match, and keeps the ETag", async () => {
    setSessionTokens({ accessToken: "access", refreshToken: "refresh", sessionId: "session-1" });
    const requests = capture(answer, { etag: '"v-header"' });
    const body = { unit: "pack" as const, quantity: 0, lowStockThreshold: null, note: null };

    const sent = await inventoryApi.sendStockChange(
      admin,
      "prod-1",
      "opening-stock",
      body,
      "key-1",
    );

    const request = requests[0]!;
    expect(request.method).toBe("post");
    expect(request.url).toBe("/admin/inventory/prod-1/opening-stock");
    expect(request.data).toBe('{"unit":"pack","quantity":0,"lowStockThreshold":null,"note":null}');
    expect(AxiosHeaders.from(request.headers).get("Idempotency-Key")).toBe("key-1");
    expect(AxiosHeaders.from(request.headers).has("If-Match")).toBe(false);
    expect(sent).toEqual({ result: answer, etag: '"v-header"' });
  });

  it("posts a receipt to the owner's route and falls back to the body's version without an ETag", async () => {
    setSessionTokens({ accessToken: "access", refreshToken: "refresh", sessionId: "session-1" });
    const requests = capture(answer);
    const body = { quantity: 12, referenceNumber: " Bill 7 ", note: null };

    const sent = await inventoryApi.sendStockChange(owner, "prod-1", "receipts", body, "key-2");

    expect(requests[0]!.url).toBe("/partner/shops/shop-1/inventory/prod-1/receipts");
    expect(requests[0]!.data).toBe('{"quantity":12,"referenceNumber":" Bill 7 ","note":null}');
    expect(AxiosHeaders.from(requests[0]!.headers).get("Idempotency-Key")).toBe("key-2");
    expect(sent.etag).toBe('"v-body"');
  });

  it("does not repeat a failed stock change by itself", async () => {
    setSessionTokens({ accessToken: "access", refreshToken: "refresh", sessionId: "session-1" });
    const adapter = vi.fn(fail(503, { code: "inventory_outcome_unknown" }));
    apiClient.defaults.adapter = adapter;

    const failure = await inventoryApi
      .sendStockChange(
        admin,
        "prod-1",
        "receipts",
        { quantity: 1, referenceNumber: null, note: null },
        "k",
      )
      .catch((error: unknown) => error);

    expect(adapter).toHaveBeenCalledTimes(1);
    expect(getErrorMessage(failure)).toBe(
      "It is not known yet whether this change was saved. Send the same request again to find out.",
    );
  });
});
