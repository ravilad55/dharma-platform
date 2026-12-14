import {
  AxiosError,
  AxiosHeaders,
  type AxiosAdapter,
  type AxiosResponse,
  type InternalAxiosRequestConfig,
} from "axios";

import { getSessionTokens, onSessionExpired, setSessionTokens } from "@/features/auth/session";

import { apiClient, refreshClient } from "./client";

function respond(
  config: InternalAxiosRequestConfig,
  status: number,
  data: unknown = {},
): Promise<AxiosResponse> {
  const response = { status, data, headers: {}, config, statusText: "" } as AxiosResponse;
  if (status >= 400) {
    return Promise.reject(
      new AxiosError(`HTTP ${status}`, "ERR_BAD_REQUEST", config, {}, response),
    );
  }
  return Promise.resolve(response);
}

const originalApiAdapter = apiClient.defaults.adapter;
const originalRefreshAdapter = refreshClient.defaults.adapter;

afterEach(() => {
  apiClient.defaults.adapter = originalApiAdapter;
  refreshClient.defaults.adapter = originalRefreshAdapter;
});

function signIn(accessToken = "old-access") {
  setSessionTokens({ accessToken, refreshToken: "refresh-1", sessionId: "session-1" });
}

describe("apiClient", () => {
  it("sends the bearer token", async () => {
    signIn();
    const adapter = vi.fn<AxiosAdapter>((config) => respond(config, 200, { ok: true }));
    apiClient.defaults.adapter = adapter;

    await apiClient.get("/orders");

    expect(new AxiosHeaders(adapter.mock.calls[0]![0].headers).get("Authorization")).toBe(
      "Bearer old-access",
    );
  });

  it("refreshes once on 401 and retries with the new token", async () => {
    signIn();
    apiClient.defaults.adapter = vi.fn<AxiosAdapter>((config) =>
      new AxiosHeaders(config.headers).get("Authorization") === "Bearer new-access"
        ? respond(config, 200, { ok: true })
        : respond(config, 401),
    );
    const refresh = vi.fn<AxiosAdapter>((config) =>
      respond(config, 200, {
        accessToken: "new-access",
        refreshToken: "refresh-2",
        sessionId: "session-1",
      }),
    );
    refreshClient.defaults.adapter = refresh;

    const [first, second] = await Promise.all([apiClient.get("/a"), apiClient.get("/b")]);

    expect(first.data).toEqual({ ok: true });
    expect(second.data).toEqual({ ok: true });
    expect(refresh).toHaveBeenCalledTimes(1);
    expect(JSON.parse(refresh.mock.calls[0]![0].data as string)).toMatchObject({
      refreshToken: "refresh-1",
    });
    expect(getSessionTokens()).toMatchObject({
      accessToken: "new-access",
      refreshToken: "refresh-2",
    });
  });

  it("ends the session when the refresh is rejected", async () => {
    signIn();
    apiClient.defaults.adapter = vi.fn<AxiosAdapter>((config) => respond(config, 401));
    refreshClient.defaults.adapter = vi.fn<AxiosAdapter>((config) => respond(config, 401));
    const expired = vi.fn();
    const unsubscribe = onSessionExpired(expired);

    await expect(apiClient.get("/a")).rejects.toMatchObject({ response: { status: 401 } });

    expect(expired).toHaveBeenCalledTimes(1);
    expect(getSessionTokens()).toBeNull();
    unsubscribe();
  });

  it("does not try to refresh failed sign-in calls", async () => {
    apiClient.defaults.adapter = vi.fn<AxiosAdapter>((config) =>
      respond(config, 401, { code: "otp_invalid" }),
    );
    const refresh = vi.fn<AxiosAdapter>();
    refreshClient.defaults.adapter = refresh;

    await expect(apiClient.post("/auth/verify-otp", {})).rejects.toBeInstanceOf(AxiosError);
    expect(refresh).not.toHaveBeenCalled();
  });
});
