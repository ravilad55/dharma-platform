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
