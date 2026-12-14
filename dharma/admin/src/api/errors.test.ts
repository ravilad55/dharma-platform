import { AxiosError, AxiosHeaders, type AxiosResponse } from "axios";

import { genericErrorMessage, getErrorMessage, isClientError, normalizeApiError } from "./errors";

function httpError(status: number, data: object = {}, headers: Record<string, string> = {}) {
  const config = { headers: new AxiosHeaders() };
  const response = { status, data, headers, config, statusText: "" } as AxiosResponse;
  return new AxiosError("Request failed", "ERR_BAD_RESPONSE", config, {}, response);
}

describe("getErrorMessage", () => {
  it("maps known API problem codes to friendly messages", () => {
    expect(getErrorMessage(httpError(401, { code: "otp_invalid" }))).toBe(
      "The verification code is incorrect.",
    );
    expect(getErrorMessage(httpError(401, { code: "otp_expired" }))).toMatch(/expired/);
  });

  it("maps role-management and concurrency problems without echoing server detail", () => {
    expect(getErrorMessage(httpError(409, { code: "last_admin", detail: "internal detail" }))).toBe(
      "At least one active administrator must remain.",
    );
    expect(getErrorMessage(httpError(403, { code: "self_grant_forbidden" }))).toMatch(/yourself/);
    expect(getErrorMessage(httpError(412, { code: "version_mismatch" }))).toMatch(
      /changed by someone else/,
    );
    expect(getErrorMessage(httpError(412))).toMatch(/changed by someone else/);
    expect(getErrorMessage(httpError(428))).toMatch(/Refresh and try again/);
  });

  it("never shows server details for 5xx responses", () => {
    const error = httpError(500, {
      title: "NullReferenceException at Foo.Bar",
      detail: "stack trace",
    });
    expect(getErrorMessage(error)).toBe(genericErrorMessage);
  });

  it("does not echo raw problem titles for unknown 4xx codes", () => {
    expect(getErrorMessage(httpError(403, { title: "Internal policy X denied" }))).toBe(
      "You do not have permission to perform this action.",
    );
  });

  it("includes the Retry-After delay for rate limiting", () => {
    expect(getErrorMessage(httpError(429, { code: "rate_limited" }, { "retry-after": "30" }))).toBe(
      "Too many attempts. Please wait 30 seconds and try again.",
    );
  });

  it("reports network failures separately", () => {
    const error = new AxiosError("Network Error", "ERR_NETWORK", { headers: new AxiosHeaders() });
    expect(getErrorMessage(error)).toMatch(/Unable to reach the Dharma server/);
    expect(normalizeApiError(error).kind).toBe("network");
  });

  it("uses the fallback for non-HTTP errors", () => {
    expect(getErrorMessage(new Error("boom"), "Fallback")).toBe("Fallback");
  });
});

describe("isClientError", () => {
  it("is true only for 4xx responses", () => {
    expect(isClientError(httpError(404))).toBe(true);
    expect(isClientError(httpError(503))).toBe(false);
    expect(isClientError(new Error("x"))).toBe(false);
  });
});
