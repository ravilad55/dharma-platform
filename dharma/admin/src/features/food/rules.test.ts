import { getErrorMessage } from "@/api/errors";
import { AxiosError, AxiosHeaders } from "axios";

import {
  applicationSchema,
  businessArchiveReasons,
  decisionSchema,
  hoursSchema,
  licenceRefusalReasons,
  licenceSchema,
  outletPermissions,
  outletSchema,
  parsePostalCodes,
  rejectionReasons,
} from "./rules";

describe("the PIN codes of a delivery area", () => {
  it("are read from any usual list, sorted and kept once", () => {
    expect(parsePostalCodes(" 411004, 411001;411038\n411001\t560001 ")).toEqual({
      codes: ["411001", "411004", "411038", "560001"],
      invalid: [],
    });
    expect(parsePostalCodes(" \n ")).toEqual({ codes: [], invalid: [] });
  });

  it("have six digits and do not start with 0", () => {
    const wrong = ["41100", "4110011", "011001", "41100a", "٤١١٠٣٨"];
    expect(parsePostalCodes(["411001", ...wrong].join(" "))).toEqual({
      codes: ["411001"],
      invalid: wrong,
    });
  });
});

describe("food form rules", () => {
  it("offers exactly the reason codes of the API", () => {
    expect(rejectionReasons.map(({ value }) => value)).toEqual([
      "not_vegetarian",
      "licence_invalid",
      "documents_incomplete",
      "duplicate_application",
      "not_eligible",
      "other",
    ]);
    expect(licenceRefusalReasons.map(({ value }) => value)).toEqual([
      "licence_not_found",
      "licence_details_mismatch",
      "licence_not_in_force",
      "licence_expired",
    ]);
  });

  it("offers an archive reason only where it can be true", () => {
    const codes = (status: Parameters<typeof businessArchiveReasons>[0]) =>
      businessArchiveReasons(status).map(({ value }) => value);
    expect(codes("pending_approval")).toEqual(["withdrawn", "business_closed", "other"]);
    expect(codes("suspended")).toEqual(["business_closed", "other"]);
    expect(codes("rejected")).toEqual(["rejected", "business_closed", "other"]);
  });

  it("asks for a note with the reason other", () => {
    expect(decisionSchema.safeParse({ reason: "other", note: " " }).success).toBe(false);
    expect(decisionSchema.safeParse({ reason: "other", note: "Why" }).success).toBe(true);
    expect(decisionSchema.safeParse({ reason: "not_eligible", note: "" }).success).toBe(true);
    expect(decisionSchema.safeParse({ reason: "", note: "" }).success).toBe(false);
    expect(decisionSchema.safeParse({ reason: "other", note: "x".repeat(501) }).success).toBe(
      false,
    );
  });

  it("checks contact data like the server", () => {
    const valid = {
      legalName: "A",
      displayName: "B",
      contactPhone: "+91 00000-00001",
      contactEmail: "",
      gstin: "",
    };
    expect(applicationSchema.parse(valid).contactPhone).toBe("+910000000001");
    for (const wrong of [
      { contactPhone: "0000000001" },
      { gstin: "123" },
      { contactEmail: "nobody" },
      { legalName: " " },
    ]) {
      expect(applicationSchema.safeParse({ ...valid, ...wrong }).success).toBe(false);
    }
  });

  it("wants both coordinates or none", () => {
    const outlet = {
      kind: "restaurant",
      name: "A",
      description: "",
      contactPhone: "+910000000001",
      addressLine1: "A",
      addressLine2: "",
      city: "A",
      state: "A",
      postalCode: "1",
      country: "IN",
      latitude: "",
      longitude: "",
      timeZoneId: "Asia/Kolkata",
    };
    expect(outletSchema.safeParse(outlet).success).toBe(true);
    expect(outletSchema.safeParse({ ...outlet, latitude: "18.5" }).success).toBe(false);
    expect(outletSchema.safeParse({ ...outlet, latitude: "91", longitude: "1" }).success).toBe(
      false,
    );
  });

  it("accepts whole days and hours past midnight, but no empty period", () => {
    const check = (opensAt: string, closesAt: string) =>
      hoursSchema.safeParse({ periods: [{ day: "monday", opensAt, closesAt }] }).success;
    expect(check("00:00", "00:00")).toBe(true);
    expect(check("18:00", "02:00")).toBe(true);
    expect(check("09:00", "09:00")).toBe(false);
    expect(check("", "09:00")).toBe(false);
  });

  it("wants 14 digits for a licence", () => {
    const check = (number: string) =>
      licenceSchema.safeParse({ number, expiresOn: "2027-01-01" }).success;
    expect(check("10000000000001")).toBe(true);
    expect(check("1000000000000")).toBe(false);
    expect(check("1000000000000A")).toBe(false);
  });

  it("gives kitchen staff only the pause, and nobody without a role anything", () => {
    expect(outletPermissions("owner")).toEqual({ mayManage: true, mayPause: true });
    expect(outletPermissions("manager")).toEqual({ mayManage: true, mayPause: true });
    expect(outletPermissions("kitchen_staff")).toEqual({ mayManage: false, mayPause: true });
    expect(outletPermissions(undefined)).toEqual({ mayManage: false, mayPause: false });
  });

  it.each([
    [409, "last_owner", /last owner/i],
    [409, "licence_missing", /no verified FSSAI licence/i],
    [409, "outlet_not_configured", /services and opening hours/i],
    [422, undefined, /check the details/i],
    [403, "permission_denied", /your role in this business/i],
    [428, "precondition_required", /refresh and try again/i],
    [503, "food_outcome_unknown", /not known yet/i],
  ])("explains %i %s", (status, code, text) => {
    const config = { headers: new AxiosHeaders() };
    const error = new AxiosError(
      "x",
      "x",
      config,
      {},
      {
        status,
        data: { code },
        headers: {},
        config,
        statusText: "",
      },
    );
    expect(getErrorMessage(error)).toMatch(text);
  });
});
