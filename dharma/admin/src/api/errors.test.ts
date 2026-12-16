import { AxiosError, AxiosHeaders, type AxiosResponse } from "axios";

import {
  genericErrorMessage,
  getErrorMessage,
  getFieldErrors,
  isClientError,
  normalizeApiError,
} from "./errors";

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

  it("tells a version that never arrived (428) apart from a change by someone else (412)", () => {
    const detail = "Send the current version in the If-Match header.";
    const notSent = "This item could not be updated safely. Refresh and try again.";
    expect(getErrorMessage(httpError(428, { code: "precondition_required", detail }))).toBe(
      notSent,
    );
    expect(getErrorMessage(httpError(428))).toBe(notSent);
    const changed = "This item was changed by someone else. Refresh and try again.";
    expect(getErrorMessage(httpError(412, { code: "version_mismatch" }))).toBe(changed);
    expect(getErrorMessage(httpError(412))).toBe(changed);
  });

  it("maps shop administration problems without echoing server detail", () => {
    const message = getErrorMessage(
      httpError(409, { code: "owner_not_eligible", detail: "The chosen owner cannot own a shop." }),
    );
    expect(message).toMatch(/active account and the Pooja shop owner role/);
    expect(message).not.toContain("chosen owner");
    expect(getErrorMessage(httpError(400, { code: "shop_invalid" }))).toMatch(/highlighted fields/);
    expect(getErrorMessage(httpError(409, { code: "shop_conflict" }))).toMatch(/conflict/);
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

describe("getFieldErrors", () => {
  it("returns the first message per field of a 400 or 409 problem", () => {
    const error = httpError(400, {
      code: "product_invalid",
      errors: { price: ["Use at most two decimal places.", "second"], sku: ["SKU is required."] },
    });
    expect(getFieldErrors(error)).toEqual({
      price: "Use at most two decimal places.",
      sku: "SKU is required.",
    });
    expect(
      getFieldErrors(httpError(409, { code: "sku_taken", errors: { sku: ["Taken."] } })),
    ).toEqual({
      sku: "Taken.",
    });
  });

  it("ignores other statuses and malformed payloads", () => {
    expect(getFieldErrors(httpError(500, { errors: { name: ["internal"] } }))).toEqual({});
    expect(getFieldErrors(httpError(400, { errors: { name: "not-an-array" } }))).toEqual({});
    expect(getFieldErrors(new Error("x"))).toEqual({});
  });

  it("maps catalog problem codes to friendly messages", () => {
    expect(getErrorMessage(httpError(413, { code: "image_too_large" }))).toBe(
      "Images can be at most 5 MB.",
    );
    expect(getErrorMessage(httpError(403, { code: "review_forbidden" }))).toMatch(/administrators/);
    expect(getErrorMessage(httpError(503, { code: "image_storage_unavailable" }))).toMatch(
      /not available right now/,
    );
    expect(getErrorMessage(httpError(500, { code: "image_storage_unavailable" }))).toBe(
      genericErrorMessage,
    );
  });
});
