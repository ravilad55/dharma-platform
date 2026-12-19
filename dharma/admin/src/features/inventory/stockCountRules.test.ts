import { AxiosHeaders, type AxiosResponse, type InternalAxiosRequestConfig } from "axios";

import { apiClient } from "@/api/client";
import { setSessionTokens } from "@/features/auth/session";

import { inventoryApi } from "./api";
import { countOutcomeText, expectedQuantityExplanation } from "./format";
import {
  createPending,
  isStorableIfMatch,
  type PendingOperation,
  pendingStorageKey,
  readPending,
} from "./pendingOperations";
import {
  countDifferenceNoteMessage,
  countedQuantityOf,
  countedQuantityProblem,
  countMissingMessage,
  countNoteProblem,
  countReservedProblem,
  noteRequiredMessage,
  stockCountSchema,
  type StockCountValues,
  toStockCountRequest,
} from "./stockRules";
import { stockOperations } from "./types";

describe("counted quantity", () => {
  it.each(["0", "1", "62", "1000000", " 7 "])("accepts %j", (text) => {
    expect(countedQuantityProblem(text)).toBeNull();
  });

  it("accepts 0 only when it is typed: missing is never read as 0", () => {
    expect(countedQuantityOf("0")).toBe(0);
    expect(countedQuantityProblem("")).toBe(countMissingMessage);
    expect(countedQuantityProblem("   ")).toBe(countMissingMessage);
    expect(countedQuantityOf("")).toBeNull();
    expect(countMissingMessage).toBe(
      "Counted quantity is required. Enter 0 if the shelf is empty.",
    );
  });

  it.each([
    ["1.5", "Enter a whole number of pieces or packs."],
    ["1,000", "Enter a whole number of pieces or packs."],
    ["1e3", "Enter a whole number of pieces or packs."],
    ["abc", "Enter a whole number of pieces or packs."],
    ["+5", "Enter a whole number of pieces or packs."],
    ["0x10", "Enter a whole number of pieces or packs."],
    ["\u0661\u0662", "Enter a whole number of pieces or packs."],
    ["-1", "Enter a number from 0 to 1000000."],
    ["1000001", "Enter a number from 0 to 1000000."],
    ["99999999999999999999", "Enter a number from 0 to 1000000."],
  ])("refuses %j without rounding", (text, message) => {
    expect(countedQuantityProblem(text)).toBe(message);
    expect(countedQuantityOf(text)).toBeNull();
  });
});

describe("note of a count", () => {
  it("may be left empty when the count matches the record", () => {
    expect(countNoteProblem("", "62", 62, false)).toBeNull();
  });

  it("must explain a difference, in the server's words", () => {
    expect(countNoteProblem("", "60", 62, false)).toBe(countDifferenceNoteMessage(62, 60));
    expect(countDifferenceNoteMessage(62, 60)).toBe(
      "Explain the difference in a note: 62 units were expected and 60 were counted.",
    );
    expect(countNoteProblem("  ", "70", 62, false)).toBe(countDifferenceNoteMessage(62, 70));
    expect(countNoteProblem("Two packs broken on the shelf", "60", 62, false)).toBeNull();
  });

  it("is required from an administrator in a partner shop, even without a difference", () => {
    expect(countNoteProblem("", "62", 62, true)).toBe(noteRequiredMessage);
    expect(countNoteProblem("", "60", 62, true)).toBe(noteRequiredMessage);
  });

  it("refuses contact details and more than 500 characters through the shared rules", () => {
    expect(countNoteProblem("Call 98765 43210", "60", 62, false)).toMatch(/phone numbers/);
    expect(countNoteProblem("ask a@b.in", "62", 62, false)).toMatch(/email addresses/);
    expect(countNoteProblem("x".repeat(501), "62", 62, false)).toBe(
      "Note must be at most 500 characters.",
    );
    expect(countNoteProblem("x".repeat(500), "62", 62, false)).toBeNull();
  });
});

describe("stock count form", () => {
  const parse = (values: StockCountValues, noteRequired = false, expected = 62) =>
    stockCountSchema(noteRequired, expected, values).safeParse(values);

  it("builds exactly { countedQuantity, note } as JSON numbers and null", () => {
    expect(toStockCountRequest({ countedQuantity: "0", note: "" })).toStrictEqual({
      countedQuantity: 0,
      note: null,
    });
    expect(toStockCountRequest({ countedQuantity: " 60 ", note: " Broken " })).toStrictEqual({
      countedQuantity: 60,
      note: " Broken ",
    });
    expect(() => toStockCountRequest({ countedQuantity: "", note: "" })).toThrow();
  });

  it("names the fields the server names", () => {
    const result = parse({ countedQuantity: "", note: "" });
    expect(result.success).toBe(false);
    expect(result.error?.issues.map((issue) => [issue.path[0], issue.message])).toEqual([
      ["countedQuantity", countMissingMessage],
    ]);
    const differs = parse({ countedQuantity: "50", note: "" });
    expect(differs.error?.issues.map((issue) => issue.path[0])).toEqual(["note"]);
    expect(parse({ countedQuantity: "62", note: "" }).success).toBe(true);
    expect(parse({ countedQuantity: "62", note: "" }, true).success).toBe(false);
  });
});

describe("reserved stock", () => {
  it("refuses a count below the reserved units and allows exactly the reserved units", () => {
    expect(countReservedProblem(4, 5, "packs")).toBe(
      "The count cannot be lower than the 5 packs reserved for orders. Check the count, or the orders that hold these units.",
    );
    expect(countReservedProblem(5, 5, "packs")).toBeNull();
    expect(countReservedProblem(0, 0, "packs")).toBeNull();
  });
});

describe("preview text", () => {
  it("says the direction in words, not by colour or sign alone", () => {
    expect(countOutcomeText(3, "packs")).toBe("Stock will increase by 3 packs.");
    expect(countOutcomeText(-2, "packs")).toBe("Stock will decrease by 2 packs.");
    expect(countOutcomeText(0, "packs")).toBe(
      "No stock adjustment is required. The physical count will still be recorded.",
    );
    expect(expectedQuantityExplanation).toBe(
      "The expected quantity is the current quantity recorded in Dharma. Enter the quantity physically counted in the shop.",
    );
  });
});

describe("stored stock count", () => {
  const record: PendingOperation = {
    version: 1,
    key: "0b6f2d4e-1c1a-4f7e-9a63-8f7b6b0b2a11",
    userId: "user-1",
    scope: { kind: "admin" },
    productId: "prod-1",
    productName: "Clay diya",
    unit: "pack",
    status: "sending",
    createdAtUtc: "2026-12-18T10:00:00.000Z",
    operation: "stock-count",
    payload: { countedQuantity: 0, note: null },
    ifMatch: '"v1-638700000000000000"',
  };
  const storageKey = pendingStorageKey("user-1", { kind: "admin" }, "prod-1", "stock-count");

  beforeEach(() => window.localStorage.clear());

  it("is a fifth operation sharing the product's slots", () => {
    expect(stockOperations).toEqual([
      "opening-stock",
      "receipts",
      "adjustments",
      "write-offs",
      "stock-count",
    ]);
  });

  it("keeps the key, the exact body and the original If-Match, and nothing secret", () => {
    expect(createPending(record)).toBe("created");
    expect(readPending(storageKey)).toStrictEqual(record);
    const raw = window.localStorage.getItem(storageKey)!;
    expect(raw).not.toMatch(/token|password|authorization/i);
  });

  it("is never stored or read without a valid If-Match", () => {
    const withoutIfMatch: Record<string, unknown> = { ...record };
    delete withoutIfMatch.ifMatch;
    window.localStorage.setItem(storageKey, JSON.stringify(withoutIfMatch));
    expect(readPending(storageKey)).toBeNull();
    window.localStorage.clear();
    expect(createPending({ ...record, ifMatch: "v1-unquoted" })).toBe("storage-failed");
    expect(window.localStorage.length).toBe(0);
  });

  it("is never stored with a body the server would refuse", () => {
    for (const countedQuantity of [-1, 1.5, 1_000_001]) {
      expect(createPending({ ...record, payload: { countedQuantity, note: null } })).toBe(
        "storage-failed",
      );
    }
    expect(window.localStorage.length).toBe(0);
  });

  it("accepts quoted and weak entity tags only", () => {
    expect(isStorableIfMatch('"v1-1"')).toBe(true);
    expect(isStorableIfMatch('W/"v1-1"')).toBe(true);
    for (const value of ["v1-1", '"', '""', '"a"b"', "", '"v1 1"']) {
      expect(isStorableIfMatch(value)).toBe(false);
    }
  });
});

describe("inventoryApi.sendStockChange for a count", () => {
  const originalAdapter = apiClient.defaults.adapter;
  afterEach(() => {
    apiClient.defaults.adapter = originalAdapter;
  });

  function capture(data: unknown, headers: Record<string, string> = {}) {
    const requests: InternalAxiosRequestConfig[] = [];
    apiClient.defaults.adapter = (config) => {
      requests.push(config);
      return Promise.resolve({
        status: 200,
        data,
        headers: new AxiosHeaders(headers),
        config,
        statusText: "",
      } as AxiosResponse);
    };
    return requests;
  }

  /** StockCountDto of a count without a difference: no movement, the version it was made against. */
  const zeroDifference = {
    productId: "prod-1",
    shopId: "shop-1",
    onHand: 62,
    reserved: 5,
    available: 57,
    updatedAtUtc: "2026-12-16T10:15:00.123456+00:00",
    version: "v1-638700000000000000",
    movements: [],
    count: {
      id: "count-1",
      expectedQuantity: 62,
      countedQuantity: 62,
      difference: 0,
      note: null,
    },
  };

  it("posts the count to the administrators' route with Idempotency-Key and If-Match", async () => {
    setSessionTokens({ accessToken: "access", refreshToken: "refresh", sessionId: "session-1" });
    const requests = capture(zeroDifference, { etag: '"v1-638700000000000000"' });

    const sent = await inventoryApi.sendStockChange(
      { kind: "admin" },
      "prod-1",
      "stock-count",
      { countedQuantity: 62, note: null },
      "key-1",
      '"v1-638700000000000000"',
    );

    const request = requests[0]!;
    expect(request.method).toBe("post");
    expect(request.url).toBe("/admin/inventory/prod-1/stock-count");
    expect(request.data).toBe('{"countedQuantity":62,"note":null}');
    const headers = AxiosHeaders.from(request.headers);
    expect(headers.get("Idempotency-Key")).toBe("key-1");
    expect(headers.get("If-Match")).toBe('"v1-638700000000000000"');
    expect(sent).toEqual({ result: zeroDifference, etag: '"v1-638700000000000000"' });
    expect(sent.result.count).toEqual(zeroDifference.count);
    expect(sent.result.movements).toEqual([]);
  });

  it("posts a count of 0 to the owner's route and falls back to the body's version", async () => {
    setSessionTokens({ accessToken: "access", refreshToken: "refresh", sessionId: "session-1" });
    const counted = {
      ...zeroDifference,
      onHand: 0,
      reserved: 0,
      available: 0,
      version: "v1-638700000000000099",
      movements: [
        {
          id: "mov-7",
          number: 7,
          type: "adjustment",
          reason: "stock_count",
          onHandBefore: 62,
          onHandDelta: -62,
          onHandAfter: 0,
          reservedDelta: 0,
          reservedAfter: 0,
          referenceNumber: null,
          note: "Shelf empty",
          actor: "partner",
        },
      ],
      count: {
        id: "count-2",
        expectedQuantity: 62,
        countedQuantity: 0,
        difference: -62,
        note: "Shelf empty",
      },
    };
    const requests = capture(counted);

    const sent = await inventoryApi.sendStockChange(
      { kind: "shop", shopId: "shop-1" },
      "prod-1",
      "stock-count",
      { countedQuantity: 0, note: "Shelf empty" },
      "key-2",
      '"v1-638700000000000000"',
    );

    expect(requests[0]!.url).toBe("/partner/shops/shop-1/inventory/prod-1/stock-count");
    expect(requests[0]!.data).toBe('{"countedQuantity":0,"note":"Shelf empty"}');
    expect(AxiosHeaders.from(requests[0]!.headers).get("If-Match")).toBe('"v1-638700000000000000"');
    expect(sent.etag).toBe('"v1-638700000000000099"');
  });
});
