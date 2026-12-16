import type { AxiosResponse, InternalAxiosRequestConfig } from "axios";

import { apiClient } from "@/api/client";

import { shopAdminApi } from "./api";
import { partnerView, saved } from "./testData";

const originalAdapter = apiClient.defaults.adapter;
afterEach(() => {
  apiClient.defaults.adapter = originalAdapter;
});

function capture(data: unknown) {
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

const shop = partnerView();
const shopPath = `/admin/shops/${shop.id}`;
const body = (request: InternalAxiosRequestConfig | undefined) =>
  JSON.parse(request?.data as string) as unknown;

describe("shopAdminApi", () => {
  it("lists with the server's query parameters, leaving out empty filters", async () => {
    const requests = capture({ items: [], page: 1, pageSize: 20, totalCount: 0 });
    const query = {
      status: "all",
      sortBy: "updatedAt",
      sortDirection: "desc",
      page: 2,
      pageSize: 50,
    } as const;
    await shopAdminApi.list({ ...query, search: "", operatedBy: "" });
    await shopAdminApi.list({ ...query, search: "Mart", operatedBy: "partner" });

    expect(requests[0]?.method).toBe("get");
    expect(requests[0]?.url).toBe("/admin/shops");
    expect(requests[0]?.params).toEqual({ ...query, search: undefined, operatedBy: undefined });
    expect(requests[1]?.params).toEqual({ ...query, search: "Mart", operatedBy: "partner" });
  });

  it("reads one shop", async () => {
    const requests = capture(shop);
    await expect(shopAdminApi.get(shop.id)).resolves.toEqual(shop);
    expect(requests[0]?.url).toBe(shopPath);
  });

  it("creates a shop without a version, and never sends a status", async () => {
    const requests = capture(saved(shop));
    await shopAdminApi.create({
      name: "Ganesh Pooja Mart",
      operatedBy: "partner",
      ownerUserId: "owner-1",
      description: null,
      contactPhone: null,
      contactEmail: null,
      city: "Thane",
    });
    expect(requests[0]?.method).toBe("post");
    expect(requests[0]?.url).toBe("/admin/shops");
    expect(requests[0]?.headers["If-Match"]).toBeUndefined();
    expect(body(requests[0])).not.toHaveProperty("isActive");
  });

  it.each([
    [
      "update",
      "put",
      "",
      () =>
        shopAdminApi.update(shop, {
          name: "Ganesh Mart",
          description: null,
          contactPhone: null,
          contactEmail: null,
          city: null,
        }),
      {
        name: "Ganesh Mart",
        description: null,
        contactPhone: null,
        contactEmail: null,
        city: null,
      },
    ],
    ["activate", "post", "/activate", () => shopAdminApi.activate(shop), undefined],
    [
      "deactivate",
      "post",
      "/deactivate",
      () => shopAdminApi.deactivate(shop, { reason: "quality_issue", explanation: null }),
      { reason: "quality_issue", explanation: null },
    ],
    [
      "changeOwnership",
      "put",
      "/ownership",
      () => shopAdminApi.changeOwnership(shop, { operatedBy: "dharma", ownerUserId: null }),
      { operatedBy: "dharma", ownerUserId: null },
    ],
  ])(
    "%s sends the version the administrator saw as If-Match",
    async (_, method, path, call, sent) => {
      const requests = capture(saved(shop));
      await expect(call()).resolves.toEqual(saved(shop));
      expect(requests[0]?.method).toBe(method);
      expect(requests[0]?.url).toBe(`${shopPath}${path}`);
      expect(requests[0]?.headers["If-Match"]).toBe('"v1-100"');
      if (sent === undefined) expect(requests[0]?.data).toBeUndefined();
      else expect(body(requests[0])).toEqual(sent);
    },
  );
});
