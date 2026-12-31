import {
  parseLanguages,
  profileSchema,
  readQuery,
  toCheckResults,
  toProfileInput,
  writeQuery,
} from "./rules";

const valid = {
  legalName: " Asha Joshi ",
  displayName: "Asha",
  description: " ",
  experienceYears: "0",
  city: "Pune",
  state: "Maharashtra",
  languages: "Marathi,  Sanskrit ,",
};

describe("rules of a profile", () => {
  it("trims, and sends an empty description as null", () => {
    expect(toProfileInput(profileSchema.parse(valid))).toEqual({
      legalName: "Asha Joshi",
      displayName: "Asha",
      description: null,
      experienceYears: 0,
      city: "Pune",
      state: "Maharashtra",
      languages: ["Marathi", "Sanskrit"],
    });
    expect(parseLanguages(" , ")).toEqual([]);
  });

  it.each([
    ["legalName", " "],
    ["displayName", "x".repeat(201)],
    ["description", "x".repeat(2001)],
    ["experienceYears", "81"],
    ["experienceYears", "-1"],
    ["experienceYears", "1.5"],
    ["experienceYears", ""],
    ["city", ""],
    ["state", "x".repeat(101)],
    ["languages", ""],
    ["languages", "Hindi, HINDI"],
    ["languages", "Hindi|Marathi"],
    ["languages", "x".repeat(41)],
    ["languages", Array.from({ length: 11 }, (_, index) => `L${index}`).join(",")],
  ])("refuses %s %j", (field, value) => {
    const result = profileSchema.safeParse({ ...valid, [field]: value });
    expect(result.error?.issues.map(({ path }) => path[0])).toEqual([field]);
  });
});

describe("checks and list state", () => {
  it("sends only recorded checks, in the fixed order", () => {
    expect(toCheckResults({ reference_contacted: false, identity_seen: true })).toEqual([
      { check: "identity_seen", passed: true },
      { check: "reference_contacted", passed: false },
    ]);
  });

  it("keeps the state in the address and ignores what is not valid", () => {
    const query = readQuery(
      new URLSearchParams("search= Pune &status=active&verification=revoked&page=3&pageSize=50"),
    );
    expect(query).toEqual({
      search: "Pune",
      providerStatus: "active",
      verificationStatus: "revoked",
      page: 3,
      pageSize: 50,
    });
    expect(readQuery(writeQuery(query))).toEqual(query);
    const fallback = readQuery(
      new URLSearchParams("status=toString&verification=x&page=0&pageSize=7"),
    );
    expect(fallback).toEqual({
      search: "",
      providerStatus: "",
      verificationStatus: "",
      page: 1,
      pageSize: 20,
    });
    expect(writeQuery(fallback).toString()).toBe("");
  });
});
