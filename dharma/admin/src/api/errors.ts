import { isAxiosError } from "axios";

/** RFC 7807 problem returned by the Dharma API (see Dharma.Api controllers). */
export interface ApiProblem {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  code?: string;
  traceId?: string;
}

export interface NormalizedApiError {
  kind: "network" | "http" | "unknown";
  status?: number;
  code?: string;
  retryAfterSeconds?: number;
  traceId?: string;
}

export const genericErrorMessage = "Something went wrong. Please try again.";

const codeMessages: Record<string, string> = {
  validation_error: "Please check the details you entered and try again.",
  otp_invalid: "The verification code is incorrect.",
  otp_expired: "The verification code has expired. Request a new code.",
  otp_superseded: "A newer verification code was sent. Enter the latest code.",
  otp_attempts_exceeded: "Too many incorrect attempts. Request a new code.",
  otp_provider_unavailable:
    "We could not send a verification code right now. Please try again later.",
};

const statusMessages: Record<number, string> = {
  400: "Please check the details you entered and try again.",
  401: "Your session has expired. Please sign in again.",
  403: "You do not have permission to perform this action.",
  404: "The requested item was not found.",
  409: "This item was changed by someone else. Refresh and try again.",
  422: "Please check the details you entered and try again.",
};

export function normalizeApiError(error: unknown): NormalizedApiError {
  if (!isAxiosError<ApiProblem>(error)) return { kind: "unknown" };
  if (!error.response) return { kind: "network" };

  const retryAfter = Number(error.response.headers["retry-after"]);
  return {
    kind: "http",
    status: error.response.status,
    code: error.response.data?.code,
    traceId: error.response.data?.traceId,
    retryAfterSeconds: Number.isFinite(retryAfter) && retryAfter > 0 ? retryAfter : undefined,
  };
}

/**
 * Converts any failure into a message that is safe to show. Server-side details (stack traces,
 * exception text, 5xx problem details) are never surfaced.
 */
export function getErrorMessage(error: unknown, fallback = genericErrorMessage): string {
  const normalized = normalizeApiError(error);

  if (normalized.kind === "network") {
    return "Unable to reach the Dharma server. Check your connection and try again.";
  }
  if (normalized.kind !== "http" || normalized.status === undefined) return fallback;
  if (normalized.status >= 500) return fallback;

  if (normalized.status === 429 || normalized.code === "rate_limited") {
    return normalized.retryAfterSeconds
      ? `Too many attempts. Please wait ${normalized.retryAfterSeconds} seconds and try again.`
      : "Too many attempts. Please wait a moment and try again.";
  }
  if (normalized.code && codeMessages[normalized.code]) return codeMessages[normalized.code]!;
  return statusMessages[normalized.status] ?? fallback;
}

export function isClientError(error: unknown): boolean {
  const { status } = normalizeApiError(error);
  return status !== undefined && status >= 400 && status < 500;
}
