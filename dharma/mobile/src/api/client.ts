import axios, { AxiosError, InternalAxiosRequestConfig } from "axios";

import { getApiBaseUrl } from "./config";
import { getErrorCode, getErrorStatus } from "./errors";
import { clearRefreshMaterial, readRefreshMaterial, writeRefreshMaterial } from "../auth/storage";
import type { AuthSession } from "../auth/types";
import { deviceId } from "../auth/device";
import { notifySessionExpired } from "../auth/sessionEvents";

const api = axios.create({
  baseURL: getApiBaseUrl(),
  headers: { "Content-Type": "application/json" },
});

let accessToken: string | null = null;
let renewal: Promise<SessionRenewal> | null = null;
let renewalEpoch = 0;

export function getAccessToken(): string | null {
  return accessToken;
}

export function setAccessToken(token: string | null) {
  accessToken = token;
}

export function clearAccessToken() {
  accessToken = null;
}

/** Long enough for a slow connection: an answer that is given up would be lost, and a refresh token works only once. */
const RENEWAL_TIMEOUT_MS = 30_000;

export type SessionRenewal =
  | { kind: "renewed"; session: AuthSession }
  /** There is no stored session, or the server has said that it is over. Nothing is stored any more. */
  | { kind: "ended" }
  /** No usable answer. The session may well be valid, so it stays stored and this can be repeated. */
  | { kind: "unavailable" };

/** The only way to renew the session. Everyone who asks while a renewal is running gets its result. */
export function renewSession(): Promise<SessionRenewal> {
  if (renewal) return renewal;
  const current = performRenewal().finally(() => {
    if (renewal === current) renewal = null;
  });
  renewal = current;
  return current;
}

/** After a login or logout. The answer of a renewal that is still running belongs to the previous session and must not touch the new state. */
export function abandonRenewal() {
  renewalEpoch++;
  renewal = null;
}

export async function refreshAccessToken(): Promise<string | null> {
  const result = await renewSession();
  return result.kind === "renewed" ? result.session.accessToken : null;
}

async function performRenewal(): Promise<SessionRenewal> {
  const epoch = renewalEpoch;
  const abandoned = () => epoch !== renewalEpoch;
  try {
    const material = await readRefreshMaterial();
    if (abandoned()) return { kind: "unavailable" };
    logDevelopment("refresh material", { accessTokenPresent: Boolean(accessToken), refreshTokenPresent: Boolean(material?.refreshToken) });
    if (!material) return endSession();

    const response = await axios.post<AuthSession>(
      `${getApiBaseUrl()}/auth/refresh`,
      { refreshToken: material.refreshToken, deviceId },
      { headers: { "Content-Type": "application/json" }, timeout: RENEWAL_TIMEOUT_MS }
    );
    logDevelopment("refresh response", { status: response.status });
    const session = response.data;
    // Anything else did not come from the auth service, for example the page of a Wi-Fi login.
    if (abandoned() || !session?.accessToken || !session.refreshToken || !session.sessionId) return { kind: "unavailable" };
    // The old token is used up. If the new one cannot be stored, the session still works until the app ends.
    await writeRefreshMaterial(session.refreshToken, session.sessionId).catch(() => logDevelopment("refresh token not stored", {}));
    if (abandoned()) return { kind: "unavailable" };
    setAccessToken(session.accessToken);
    return { kind: "renewed", session };
  } catch (error) {
    const response = (error as AxiosError<{ type?: string; title?: string; detail?: string; code?: string }>).response;
    logDevelopment("refresh failure", { status: response?.status, type: response?.data?.type, title: response?.data?.title, detail: response?.data?.detail, code: response?.data?.code });
    if (abandoned() || !isSessionRefusal(error)) return { kind: "unavailable" };
    await clearRefreshMaterial().catch(() => undefined);
    return abandoned() ? { kind: "unavailable" } : endSession();
  }
}

/**
 * Whether the auth service itself has refused the refresh token as unknown, expired, revoked or already used. It always names a code.
 * No answer, 409 (another renewal is running), 429, 5xx and answers of proxies or Wi-Fi logins say nothing about the session.
 */
function isSessionRefusal(error: unknown): boolean {
  const status = getErrorStatus(error);
  return (status === 401 || status === 422) && getErrorCode(error) !== undefined;
}

function endSession(): SessionRenewal {
  clearAccessToken();
  notifySessionExpired();
  return { kind: "ended" };
}

function logDevelopment(message: string, details: Record<string, unknown>) {
  if (typeof __DEV__ !== "undefined" && __DEV__) console.warn(`[Dharma auth] ${message}`, details);
}

api.interceptors.request.use((config) => {
  if (accessToken) {
    config.headers.Authorization = `Bearer ${accessToken}`;
  }
  return config;
});

api.interceptors.response.use(
  (response) => response,
  async (error: AxiosError) => {
    const request = error.config as (InternalAxiosRequestConfig & { _authRetry?: boolean }) | undefined;

    // Do not attempt refresh on auth endpoints or if already retried once
    if (
      error.response?.status !== 401 ||
      !request ||
      request._authRetry ||
      request.url?.includes("/auth/refresh") ||
      request.url?.includes("/auth/verify-otp") ||
      request.url?.includes("/auth/request-otp")
    ) {
      throw error;
    }

    request._authRetry = true;

    // The token was renewed while this request was on its way. Another renewal would only use up the new refresh token.
    const renewedMeanwhile = accessToken !== null && request.headers.Authorization !== `Bearer ${accessToken}`;
    if (!renewedMeanwhile) {
      const result = await renewSession();
      if (result.kind === "ended") throw error;
      // Not the 401, which would look like a refused session, and not the refusal of the renewal: its 409 is about the session, and the
      // checkout would take it for the final answer to an order. For the caller the server could not be reached.
      if (result.kind === "unavailable") throw new AxiosError("Network Error", AxiosError.ERR_NETWORK, request);
    }

    request.headers.Authorization = `Bearer ${accessToken}`;
    return api(request);
  },
);

export default api;
