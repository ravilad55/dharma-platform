import axios, { type AxiosError, type InternalAxiosRequestConfig } from "axios";

import { env } from "@/config/env";
import { getDeviceId } from "@/features/auth/deviceId";
import { getSessionTokens, notifySessionExpired, setSessionTokens } from "@/features/auth/session";
import type { AuthSession } from "@/features/auth/types";

const baseConfig = {
  baseURL: env.apiBaseUrl,
  timeout: 15_000,
  headers: { "Content-Type": "application/json", Accept: "application/json" },
};

/** Client for all Dharma API calls. Adds the bearer token and renews it once on a 401. */
export const apiClient = axios.create(baseConfig);

/** Interceptor-free client used for the token refresh itself, so a failed refresh cannot loop. */
export const refreshClient = axios.create(baseConfig);

const anonymousAuthPaths = ["/auth/request-otp", "/auth/verify-otp", "/auth/refresh"];

type RetriableRequest = InternalAxiosRequestConfig & { _authRetried?: boolean };

let refreshInFlight: Promise<string | null> | null = null;

async function performRefresh(): Promise<string | null> {
  const tokens = getSessionTokens();
  if (!tokens) return null;
  try {
    const response = await refreshClient.post<AuthSession>("/auth/refresh", {
      refreshToken: tokens.refreshToken,
      deviceId: getDeviceId(),
    });
    setSessionTokens(response.data);
    return response.data.accessToken;
  } catch {
    return null;
  }
}

/** Renews the access token. Concurrent callers share one refresh request. */
export function refreshAccessToken(): Promise<string | null> {
  refreshInFlight ??= performRefresh().finally(() => {
    refreshInFlight = null;
  });
  return refreshInFlight;
}

apiClient.interceptors.request.use((config) => {
  const tokens = getSessionTokens();
  if (tokens) config.headers.Authorization = `Bearer ${tokens.accessToken}`;
  return config;
});

apiClient.interceptors.response.use(
  (response) => response,
  async (error: AxiosError) => {
    const request = error.config as RetriableRequest | undefined;
    const isAnonymousAuthCall = anonymousAuthPaths.some((path) => request?.url?.endsWith(path));
    if (
      error.response?.status !== 401 ||
      !request ||
      request._authRetried ||
      isAnonymousAuthCall ||
      !getSessionTokens()
    ) {
      throw error;
    }

    request._authRetried = true;
    const accessToken = await refreshAccessToken();
    if (!accessToken) {
      notifySessionExpired();
      throw error;
    }

    request.headers.Authorization = `Bearer ${accessToken}`;
    return apiClient(request);
  },
);
