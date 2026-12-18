import {
  containsContactDetails,
  noteProblem,
  noteRequiredMessage,
  openingQuantityMissingMessage,
  openingStockSchema,
  parseWholeNumber,
  quantityProblem,
  receiptQuantityMissingMessage,
  receiptSchema,
  referenceNumberProblem,
  thresholdProblem,
  toOpeningStockRequest,
  toReceiptRequest,
  wholeNumberMessage,
} from "./stockRules";

describe("whole numbers", () => {
  it("accepts plain digits only", () => {
    expect(parseWholeNumber("0")).toBe(0);
    expect(parseWholeNumber(" 12 ")).toBe(12);
    for (const text of ["", "1.5", "1,000", "-1", "+1", "1e3", "0x10", "١٢", "12 3"]) {
      expect(parseWholeNumber(text)).toBeNull();
    }
  });

  it("refuses missing, fractions, negatives and values out of range with the server's messages", () => {
    expect(quantityProblem("", 0, openingQuantityMissingMessage)).toBe(
      openingQuantityMissingMessage,
    );
    expect(quantityProblem("   ", 1, receiptQuantityMissingMessage)).toBe(
      receiptQuantityMissingMessage,
    );
    expect(quantityProblem("2.5", 0, "")).toBe(wholeNumberMessage);
    expect(quantityProblem("abc", 0, "")).toBe(wholeNumberMessage);
    expect(quantityProblem("-3", 0, "")).toBe("Enter a number from 0 to 1000000.");
    expect(quantityProblem("1000001", 0, "")).toBe("Enter a number from 0 to 1000000.");
    expect(quantityProblem("99999999999999999999", 1, "")).toBe(
      "Enter a number from 1 to 1000000.",
    );
    expect(quantityProblem("0", 1, "")).toBe("Enter a number from 1 to 1000000.");
    expect(quantityProblem("0", 0, "")).toBeNull();
    expect(quantityProblem("1000000", 1, "")).toBeNull();
  });

  it("allows an empty threshold and refuses fractions, negatives and values above the column", () => {
    expect(thresholdProblem("")).toBeNull();
    expect(thresholdProblem("0")).toBeNull();
    expect(thresholdProblem("2147483647")).toBeNull();
    expect(thresholdProblem("2147483648")).toMatch(/^Enter a number from 0 to 2147483647/);
    expect(thresholdProblem("-1")).toMatch(/^Enter a number from 0 to 2147483647/);
    expect(thresholdProblem("1.5")).toBe(wholeNumberMessage);
  });
});

describe("contact details in notes (copy of ShopAdministrationService.ContainsContactDetails)", () => {
  it.each([
    "Call 9876543210",
    "Call 98765 43210",
    "Tel +91 (98765) 432-10",
    "In Devanagari: ९८७६५४३२१०",
    "Mixed ९८७6543 digits",
    "Mail stock@example.in",
  ])("refuses %s", (text) => {
    expect(containsContactDetails(text)).toBe(true);
  });

  it.each([
    "Delivered on 2027-01-15",
    "Delivered on 15-01-2027 and 01-15-2027",
    "Batch 123456 counted",
    "Bill 12/34/567 checked",
    "Box of 12, 34 boxes, 567 g",
    "an @ sign alone",
  ])("allows %s", (text) => {
    expect(containsContactDetails(text)).toBe(false);
  });

  it("counts a date's digits as nothing but does not let it join two halves of a number", () => {
    // The date is blanked to spaces, and spaces do not end a run: 4 + 3 digits make a phone number.
    expect(containsContactDetails("1234 2027-01-15 567")).toBe(true);
    expect(containsContactDetails("1234 2027-01-15 x 567")).toBe(false);
  });

  it("requires a note only where asked, and limits its length", () => {
    expect(noteProblem("", false)).toBeNull();
    expect(noteProblem("  ", true)).toBe(noteRequiredMessage);
    expect(noteProblem("x".repeat(500), true)).toBeNull();
    expect(noteProblem(` ${"x".repeat(500)} `, false)).toBeNull();
    expect(noteProblem("x".repeat(501), false)).toBe("Note must be at most 500 characters.");
    expect(noteProblem("ring 98765 43210", false)).toMatch(/^Leave out phone numbers/);
  });

  it("does not check a supplier bill number for contact details", () => {
    expect(referenceNumberProblem("INV-2026-98765432")).toBeNull();
    expect(referenceNumberProblem("x".repeat(101))).toBe(
      "Reference number must be at most 100 characters.",
    );
  });
});

describe("form schemas and request bodies", () => {
  it("builds an opening-stock body with JSON numbers, 0 only when typed", () => {
    const schema = openingStockSchema(false);
    const zero = schema.parse({ unit: "piece", quantity: "0", lowStockThreshold: "", note: " " });
    expect(toOpeningStockRequest(zero)).toEqual({
      unit: "piece",
      quantity: 0,
      lowStockThreshold: null,
      note: null,
    });
    const pack = schema.parse({
      unit: "pack",
      quantity: "40",
      lowStockThreshold: "5",
      note: "First count",
    });
    expect(toOpeningStockRequest(pack)).toEqual({
      unit: "pack",
      quantity: 40,
      lowStockThreshold: 5,
      note: "First count",
    });
    const missing = schema.safeParse({ unit: "", quantity: "", lowStockThreshold: "", note: "" });
    expect(missing.success).toBe(false);
    expect(missing.error?.issues.map((issue) => [issue.path[0], issue.message])).toEqual([
      ["unit", "Choose piece or pack."],
      ["quantity", openingQuantityMissingMessage],
    ]);
  });

  it("requires the note for an administrator in a partner shop", () => {
    const values = { unit: "piece", quantity: "3", lowStockThreshold: "", note: "" };
    expect(openingStockSchema(false).safeParse(values).success).toBe(true);
    expect(openingStockSchema(true).safeParse(values).success).toBe(false);
    const receipt = { quantity: "3", referenceNumber: "", note: "" };
    expect(receiptSchema(false).safeParse(receipt).success).toBe(true);
    expect(receiptSchema(true).safeParse(receipt).error?.issues[0]?.message).toBe(
      noteRequiredMessage,
    );
  });

  it("keeps the bill number exactly as typed and sends blank text as null", () => {
    const values = receiptSchema(false).parse({
      quantity: "12",
      referenceNumber: "  Bill/0042 ",
      note: "",
    });
    expect(toReceiptRequest(values)).toEqual({
      quantity: 12,
      referenceNumber: "  Bill/0042 ",
      note: null,
    });
  });
});
