import type { z } from "zod";

import { createPending, pendingStorageKey, readPending } from "./pendingOperations";
import {
  adjustmentChangeProblem,
  adjustmentDirection,
  adjustmentFormatMessage,
  adjustmentMissingMessage,
  adjustmentRangeMessage,
  adjustmentReasonProblem,
  adjustmentReasonsFor,
  adjustmentSchema,
  contactDetailsMessage,
  noteRequiredMessage,
  parseSignedWholeNumber,
  reasonMissingMessage,
  stockChangeProblem,
  toAdjustmentRequest,
  toWriteOffRequest,
  wholeNumberMessage,
  writeOffReasonProblem,
  writeOffReasonsFor,
  writeOffSchema,
} from "./stockRules";
import type { PendingOperation } from "./pendingOperations";

/** The field messages of a schema built from `values`, by field. */
function problems(schema: z.ZodType, values: unknown): Record<string, string> {
  const result = schema.safeParse(values);
  if (result.success) return {};
  return Object.fromEntries(
    result.error.issues.map((issue) => [issue.path.join("."), issue.message]),
  );
}

const adjustment = (
  overrides: Partial<{ quantityChange: string; reason: string; note: string }>,
) => ({
  quantityChange: "5",
  reason: "found",
  note: "",
  ...overrides,
});
const checkAdjustment = (values: ReturnType<typeof adjustment>, noteRequired = false) =>
  problems(adjustmentSchema(noteRequired, values), values);

const writeOff = (
  overrides: Partial<{ type: string; quantity: string; reason: string; note: string }>,
) => ({ type: "damage", quantity: "5", reason: "broken", note: "", ...overrides });
const checkWriteOff = (values: ReturnType<typeof writeOff>, noteRequired = false) =>
  problems(writeOffSchema(noteRequired, values), values);

describe("adjustment quantity", () => {
  it("reads a signed whole number: positive adds, negative removes", () => {
    expect(parseSignedWholeNumber("5")).toBe(5);
    expect(parseSignedWholeNumber("+5")).toBe(5);
    expect(parseSignedWholeNumber("-3")).toBe(-3);
    expect(parseSignedWholeNumber(" -3 ")).toBe(-3);
    expect(adjustmentDirection("5")).toBe("increase");
    expect(adjustmentDirection("+5")).toBe("increase");
    expect(adjustmentDirection("-3")).toBe("decrease");
  });

  it.each(["0", "+0", "-0", "000", "-000"])("refuses zero (%s), negative zero included", (text) => {
    expect(adjustmentChangeProblem(text)).toBe(adjustmentRangeMessage);
    expect(adjustmentDirection(text)).toBeNull();
    // Never read as a removal.
    expect(Object.is(parseSignedWholeNumber(text), -0)).toBe(false);
  });

  it.each(["2.5", "-2.5", "5.0", "1/2", "½"])(
    "refuses the fraction %s, never rounding it",
    (text) => {
      expect(adjustmentChangeProblem(text)).toBe(adjustmentFormatMessage);
    },
  );

  it.each([
    "abc",
    "5a",
    "1e3",
    "0x10",
    '"5"',
    "'5'",
    "- 5",
    "--5",
    "+-5",
    "5-",
    "1,000",
    "1 000",
    "\u22125",
    "５",
    "١٢",
    "Infinity",
    "NaN",
  ])("refuses the numeric string or invalid characters %j", (text) => {
    expect(adjustmentChangeProblem(text)).toBe(adjustmentFormatMessage);
    expect(adjustmentDirection(text)).toBeNull();
  });

  it("refuses values beyond ±1,000,000 and accepts the limits", () => {
    expect(adjustmentChangeProblem("1000000")).toBeNull();
    expect(adjustmentChangeProblem("-1000000")).toBeNull();
    expect(adjustmentChangeProblem("1000001")).toBe(adjustmentRangeMessage);
    expect(adjustmentChangeProblem("-1000001")).toBe(adjustmentRangeMessage);
    expect(adjustmentChangeProblem("-99999999999999999999")).toBe(adjustmentRangeMessage);
    expect(adjustmentRangeMessage).toBe("Enter a number from -1000000 to 1000000, but not 0.");
  });

  it("requires a value: missing is never 0", () => {
    expect(adjustmentChangeProblem("")).toBe(adjustmentMissingMessage);
    expect(adjustmentChangeProblem("  ")).toBe(adjustmentMissingMessage);
  });

  it("sends the change as a JSON integer, never a string", () => {
    const body = toAdjustmentRequest(adjustment({ quantityChange: " -3 ", reason: "lost" }));
    expect(body).toStrictEqual({ quantityChange: -3, reason: "lost", note: null });
    expect(JSON.stringify(body)).toBe('{"quantityChange":-3,"reason":"lost","note":null}');
  });
});

describe("adjustment reasons", () => {
  it("offer exactly the server's reasons per direction, never stock_count", () => {
    expect(adjustmentReasonsFor("increase")).toEqual(["found", "entry_error", "other"]);
    expect(adjustmentReasonsFor("decrease")).toEqual([
      "lost",
      "returned_to_supplier",
      "entry_error",
      "other",
    ]);
    expect([
      ...adjustmentReasonsFor("increase"),
      ...adjustmentReasonsFor("decrease"),
    ]).not.toContain("stock_count");
  });

  it("refuse a reason of the other direction, stock_count and unknown codes", () => {
    expect(adjustmentReasonProblem("lost", "increase")).toMatch(/does not fit an increase/);
    expect(adjustmentReasonProblem("found", "decrease")).toMatch(/does not fit a decrease/);
    expect(adjustmentReasonProblem("stock_count", "increase")).toBe(reasonMissingMessage);
    expect(adjustmentReasonProblem("stock_count", null)).toBe(reasonMissingMessage);
    expect(adjustmentReasonProblem("damaged", "decrease")).toBe(reasonMissingMessage);
    expect(adjustmentReasonProblem("", "decrease")).toBe(reasonMissingMessage);
    expect(adjustmentReasonProblem("entry_error", "increase")).toBeNull();
    expect(adjustmentReasonProblem("entry_error", "decrease")).toBeNull();
  });

  it("are checked against the direction of the values being validated", () => {
    expect(checkAdjustment(adjustment({ quantityChange: "-3", reason: "found" }))).toEqual({
      reason: "This reason does not fit a decrease. Choose another.",
    });
    expect(checkAdjustment(adjustment({ quantityChange: "-3", reason: "lost" }))).toEqual({});
  });
});

describe("adjustment note", () => {
  it.each(["other", "entry_error"])("is required for %s", (reason) => {
    const found = checkAdjustment(adjustment({ reason }));
    expect(found.note).toMatch(/the reason ".*" needs one/);
    expect(checkAdjustment(adjustment({ reason, note: "Counted twice on Monday" }))).toEqual({});
  });

  it("is optional for found, lost and returned_to_supplier, except for an administrator in a partner shop", () => {
    expect(checkAdjustment(adjustment({ reason: "found" }))).toEqual({});
    expect(checkAdjustment(adjustment({ quantityChange: "-1", reason: "lost" }))).toEqual({});
    expect(
      checkAdjustment(adjustment({ quantityChange: "-1", reason: "returned_to_supplier" }), true),
    ).toEqual({ note: noteRequiredMessage });
  });

  it("refuses contact details and more than 500 characters", () => {
    expect(checkAdjustment(adjustment({ note: "Ask 98765 43210" })).note).toBe(
      contactDetailsMessage,
    );
    expect(checkAdjustment(adjustment({ note: "mail ravi@example.com" })).note).toBe(
      contactDetailsMessage,
    );
    expect(checkAdjustment(adjustment({ note: "x".repeat(501) })).note).toBe(
      "Note must be at most 500 characters.",
    );
    expect(checkAdjustment(adjustment({ note: "x".repeat(500) }))).toEqual({});
  });
});

describe("write-offs", () => {
  it("offer exactly the server's reasons per type, and no expiry reason", () => {
    expect(writeOffReasonsFor("damage")).toEqual(["damaged", "broken", "contaminated"]);
    expect(writeOffReasonsFor("wastage")).toEqual(["wilted", "spoiled", "unsold_discarded"]);
    expect([...writeOffReasonsFor("damage"), ...writeOffReasonsFor("wastage")].join()).not.toMatch(
      /expir/,
    );
  });

  it("refuse a reason of the other type", () => {
    expect(writeOffReasonProblem("wilted", "damage")).toMatch(/does not fit damage/);
    expect(writeOffReasonProblem("broken", "wastage")).toMatch(/does not fit wastage/);
    expect(writeOffReasonProblem("lost", "damage")).toBe(reasonMissingMessage);
    expect(writeOffReasonProblem("", "damage")).toBe(reasonMissingMessage);
  });

  it("require a type, a reason and a whole quantity from 1 to 1,000,000", () => {
    expect(checkWriteOff(writeOff({ type: "", reason: "" }))).toEqual({
      type: "Choose damage or wastage.",
      reason: reasonMissingMessage,
    });
    expect(checkWriteOff(writeOff({ type: "expired" })).type).toBe("Choose damage or wastage.");
    for (const quantity of ["0", "-5", "1000001"]) {
      expect(checkWriteOff(writeOff({ quantity })).quantity).toBe(
        "Enter a number from 1 to 1000000.",
      );
    }
    for (const quantity of ["2.5", '"5"', "5 packs", "1e2"]) {
      expect(checkWriteOff(writeOff({ quantity })).quantity).toBe(wholeNumberMessage);
    }
    expect(checkWriteOff(writeOff({ quantity: "" })).quantity).toBe("Quantity is required.");
    expect(checkWriteOff(writeOff({ quantity: "1000000" }))).toEqual({});
  });

  it("need a note only from an administrator in a partner shop, and refuse an invalid one", () => {
    expect(checkWriteOff(writeOff({}))).toEqual({});
    expect(checkWriteOff(writeOff({}), true)).toEqual({ note: noteRequiredMessage });
    expect(checkWriteOff(writeOff({ note: "Call 9876543210" }), true).note).toBe(
      contactDetailsMessage,
    );
  });

  it("send the movement type, a JSON integer and the reason", () => {
    expect(
      toWriteOffRequest(
        writeOff({ type: "wastage", quantity: "7", reason: "spoiled", note: " x " }),
      ),
    ).toStrictEqual({ type: "wastage", quantity: 7, reason: "spoiled", note: " x " });
  });
});

describe("what the stock allows (copy of the server's refusals)", () => {
  const stock = { onHand: 100, reserved: 20 };

  it("lets the whole unreserved quantity be removed, and not one unit more", () => {
    expect(stockChangeProblem(-80, stock, "packs")).toBeNull();
    expect(stockChangeProblem(-81, stock, "packs")).toBe(
      "At most 80 packs can be removed: 100 are on hand, and 20 of them are reserved for orders.",
    );
  });

  it("never lets the stock go below zero", () => {
    expect(stockChangeProblem(-12, { onHand: 12, reserved: 0 }, "pieces")).toBeNull();
    expect(stockChangeProblem(-13, { onHand: 12, reserved: 0 }, "pieces")).toMatch(
      /^Only 12 pieces are on hand/,
    );
  });

  it("keeps at most 1,000,000 units on hand", () => {
    expect(stockChangeProblem(999_900, stock, "packs")).toBeNull();
    expect(stockChangeProblem(999_901, stock, "packs")).toMatch(
      /can be on hand, and 100 already are/,
    );
  });
});

describe("stored adjustment and write-off requests", () => {
  const base = {
    version: 1 as const,
    key: "0f8fad5b-d9cb-469f-a165-70867728950e",
    userId: "user-1",
    scope: { kind: "admin" as const },
    productId: "prod-1",
    productName: "Clay diya",
    unit: "pack",
    status: "uncertain" as const,
    createdAtUtc: "2026-12-18T10:00:00.000Z",
  };

  it("are kept with their exact body", () => {
    const record: PendingOperation = {
      ...base,
      operation: "adjustments",
      payload: { quantityChange: -3, reason: "lost", note: null },
    };
    expect(createPending(record)).toBe("created");
    expect(
      readPending(pendingStorageKey("user-1", { kind: "admin" }, "prod-1", "adjustments")),
    ).toEqual(record);
  });

  it.each([
    ["a reason of the other direction", { quantityChange: 3, reason: "lost", note: null }],
    ["stock_count", { quantityChange: -3, reason: "stock_count", note: null }],
    ["zero", { quantityChange: 0, reason: "other", note: null }],
    ["a string quantity", { quantityChange: "-3", reason: "lost", note: null }],
    ["a fraction", { quantityChange: -2.5, reason: "lost", note: null }],
  ])("are never read back (and so never sent) with %s", (_, payload) => {
    const key = pendingStorageKey("user-1", { kind: "admin" }, "prod-1", "adjustments");
    window.localStorage.setItem(
      key,
      JSON.stringify({ ...base, operation: "adjustments", payload }),
    );
    expect(readPending(key)).toBeNull();
  });

  it("keep a write-off's type and refuse a reason of the other type", () => {
    const key = pendingStorageKey("user-1", { kind: "admin" }, "prod-1", "write-offs");
    const good = { type: "wastage", quantity: 4, reason: "wilted", note: null };
    window.localStorage.setItem(
      key,
      JSON.stringify({ ...base, operation: "write-offs", payload: good }),
    );
    expect(readPending(key)?.payload).toEqual(good);
    window.localStorage.setItem(
      key,
      JSON.stringify({ ...base, operation: "write-offs", payload: { ...good, type: "damage" } }),
    );
    expect(readPending(key)).toBeNull();
  });

  afterEach(() => window.localStorage.clear());
});
