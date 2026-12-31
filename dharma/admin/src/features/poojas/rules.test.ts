import { AxiosError, AxiosHeaders, type AxiosResponse } from "axios";

import {
  changedParts,
  contentSchema,
  formatDuration,
  readQuery,
  serverFieldErrors,
  toContentInput,
  toForm,
  writeQuery,
} from "./rules";
import { categoryId, flowers, lamp, productId, revision } from "./testData";

const form = (over: object = {}) => ({ ...toForm(revision()), ...over });
const problems = (over: object) => {
  const result = contentSchema.safeParse(form(over));
  return result.success ? [] : result.error.issues.map(({ path }) => path.join("."));
};

describe("content of a Pooja", () => {
  it("goes through the form unchanged, with amounts in whole paise", () => {
    expect(toContentInput(contentSchema.parse(form()))).toEqual({
      categoryId,
      name: "Test Pooja",
      shortDescription: "A short text",
      description: "A long text",
      instructions: "Clean the room",
      locationNotes: null,
      durationMinutes: 150,
      requiredPandits: 2,
      languages: ["Marathi", "Sanskrit"],
      basePriceMinor: 250050,
      charges: [{ name: "Extra recitation", description: "One more hour", amountMinor: 50000 }],
      samagriArrangement: "pandit",
      samagri: [
        {
          name: "Lamp",
          description: null,
          quantity: 2,
          unit: "pieces",
          isMandatory: true,
          suppliedBy: "dharma",
          productId,
        },
        {
          name: "Flowers",
          description: "Fresh ones",
          quantity: 1.5,
          unit: "kg",
          isMandatory: false,
          suppliedBy: "customer",
          productId: null,
        },
      ],
      displayOrder: 5,
    });
  });

  it.each([
    ["1.15", 115],
    ["2,500", 250000],
    ["1000000", 100_000_000],
  ])("reads %s rupees as %i paise", (basePrice, paise) => {
    expect(toContentInput(contentSchema.parse(form({ basePrice }))).basePriceMinor).toBe(paise);
  });

  it.each(["", "0", "-5", "1.005", "1000000.01", "free"])("refuses the price %j", (basePrice) => {
    expect(problems({ basePrice })).toEqual(["basePrice"]);
  });

  it.each([
    [{ requiredPandits: "0" }, "requiredPandits"],
    [{ requiredPandits: "1.5" }, "requiredPandits"],
    [{ durationMinutes: "100" }, "durationMinutes"],
    [{ durationMinutes: "1455" }, "durationMinutes"],
    [{ categoryId: "" }, "categoryId"],
    [{ samagriArrangement: undefined }, "samagriArrangement"],
    [{ languages: "Marathi, marathi" }, "languages"],
  ])("refuses %j", (over, field) => {
    expect(problems(over)).toEqual([field]);
  });

  it("needs a description and an amount for each charge", () => {
    expect(problems({ charges: [{ name: "Extra", description: " ", amount: "0" }] })).toEqual([
      "charges.0.description",
      "charges.0.amount",
    ]);
  });

  it("checks quantity and unit of an item", () => {
    const item = (over: object) => ({
      samagri: [{ ...toForm(revision()).samagri![1]!, ...over }],
    });
    expect(problems(item({ quantity: "0.001" }))).toEqual([]);
    expect(problems(item({ quantity: "", unit: "" }))).toEqual([]);
    expect(problems(item({ quantity: "" }))).toEqual(["samagri.0.quantity"]);
    expect(problems(item({ quantity: "1.2345" }))).toEqual(["samagri.0.quantity"]);
    expect(problems(item({ quantity: "0" }))).toEqual(["samagri.0.quantity"]);
  });

  it("chooses no arrangement beforehand for a new Pooja", () => {
    expect(toForm(null).samagriArrangement).toBeUndefined();
  });
});

it("puts messages of the server on the fields of the form", () => {
  const config = { headers: new AxiosHeaders() };
  const errors = {
    basePriceMinor: ["a"],
    "charges[0].amountMinor": ["b"],
    "samagri[12].productId": ["c"],
  };
  const response = { status: 400, data: { errors }, headers: {}, config } as AxiosResponse;
  expect(serverFieldErrors(new AxiosError("refused", "", config, {}, response))).toEqual([
    ["basePrice", "a"],
    ["charges.0.amount", "b"],
    ["samagri.12.product", "c"],
  ]);
});

it("names the parts that differ, and no change of the shop", () => {
  const before = revision();
  expect(changedParts(before, revision({ number: 2 }))).toEqual([]);
  const soldOut = { ...lamp, product: { ...lamp.product!, isVisibleToCustomers: false } };
  expect(changedParts(before, revision({ samagri: [soldOut, flowers] }))).toEqual([]);
  expect(
    changedParts(
      before,
      revision({ basePriceMinor: 1, samagri: [flowers, lamp], languages: ["Marathi"] }),
    ),
  ).toEqual(["languages", "base price", "samagri checklist"]);
});

it.each([
  [15, "15 min"],
  [60, "1 h"],
  [150, "2 h 30 min"],
])("writes %i minutes as %s", (minutes, text) => {
  expect(formatDuration(minutes)).toBe(text);
});

it("keeps the list's state in the address and ignores what is not valid", () => {
  const query = {
    search: "Test",
    categoryId,
    status: "pending_approval",
    page: 2,
    pageSize: 50,
  } as const;
  expect(readQuery(writeQuery(query))).toEqual(query);
  expect(readQuery(new URLSearchParams("status=released&category=x&page=-1&pageSize=7"))).toEqual({
    search: "",
    categoryId: "",
    status: "",
    page: 1,
    pageSize: 20,
  });
});
