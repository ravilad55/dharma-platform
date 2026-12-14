import type { AxiosResponse, InternalAxiosRequestConfig } from "axios";

import { apiClient } from "@/api/client";

import { accessControlApi } from "./api";
import type { AdminUser } from "./types";

const user: AdminUser = {
  id: "0b6f0c9e-1d2a-4c55-9a51-2f3c4d5e6f70",
  displayName: "Ravi",
  maskedPhone: "+91******0002",
  isActive: true,
  roles: ["CUSTOMER"],
  createdAtUtc: "2026-01-01T00:00:00Z",
  version: "r1-0123456789abcdef",
};

const originalAdapter = apiClient.defaults.adapter;
afterEach(() => {
  apiClient.defaults.adapter = originalAdapter;
});

function capture() {
  const requests: InternalAxiosRequestConfig[] = [];
  apiClient.defaults.adapter = (config) => {
    requests.push(config);
    return Promise.resolve({
      status: 200,
      data: user,
      headers: {},
      config,
      statusText: "",
    } as AxiosResponse);
  };
  return requests;
}

describe("accessControlApi", () => {
  it.each([
    ["assign", "put"],
    ["remove", "delete"],
  ] as const)("%s sends the version the admin saw as If-Match", async (action, method) => {
    const requests = capture();
    await accessControlApi.changeRole({ user, roleCode: "POOJA_SHOP", action });

    expect(requests).toHaveLength(1);
    expect(requests[0]?.method).toBe(method);
    expect(requests[0]?.url).toBe(`/admin/users/${user.id}/roles/POOJA_SHOP`);
    expect(requests[0]?.headers["If-Match"]).toBe('"r1-0123456789abcdef"');
  });

  it("omits empty filters from the user query", async () => {
    const requests = capture();
    await accessControlApi.getUsers({ page: 2, pageSize: 50, sort: "name", search: "", role: "" });
    expect(requests[0]?.params).toEqual({
      search: undefined,
      role: undefined,
      sort: "name",
      page: 2,
      pageSize: 50,
    });
  });
});
