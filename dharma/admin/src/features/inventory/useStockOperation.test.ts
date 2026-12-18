import { QueryClient } from "@tanstack/react-query";

import type { ProductScope } from "@/features/catalog/types";
import type { FakeLockManager } from "@/test/fakeLocks";
import { installFakeLocks } from "@/test/fakeLocks";

import type { PendingOperation } from "./pendingOperations";
import {
  archivePending,
  createPending,
  pendingStorageKey,
  readArchive,
  readPending,
  removePending,
  storageKeyOf,
  updatePending,
} from "./pendingOperations";
import { productLockName } from "./productLock";
import { networkFailure, problem, problemWithTrace, timeoutFailure } from "./testErrors";
import { classifyFailure } from "./useStockOperation";

/**
 * A scripted server: the stock it reports, and every stock change it received with a handle to answer it.
 * Shared by all module instances ("tabs") of a test, as one server is.
 */
const server = vi.hoisted(() => {
  type Answer = "ok" | Error;
  const state = {
    version: "v1" as string | null,
    onHand: 62 as number | null,
    counter: 1,
    sends: [] as { key: string; payload: { quantity: number }; answer: (a: Answer) => void }[],
    /** Answer every new request at once with this. */
    auto: null as Answer | null,
    reset() {
      state.version = "v1";
      state.onHand = 62;
      state.counter = 1;
      state.sends = [];
      state.auto = null;
    },
  };
  return state;
});

vi.mock("./api", () => ({
  inventoryApi: {
    get: vi.fn(() =>
      Promise.resolve({
        item: {
          productId: "prod-1",
          productName: "Clay diya",
          sku: "DIYA-1",
          shopId: "shop-1",
          shopName: "Lakshmi Stores",
          onHand: server.onHand,
          reserved: server.onHand === null ? null : 0,
          available: server.onHand,
          shortage: server.onHand === null ? null : 0,
          unit: server.onHand === null ? null : "pack",
          stockStatus: server.onHand === null ? "not_configured" : "in_stock",
          lowStockThreshold: null,
          trackingMode: "none",
          updatedAtUtc: null,
          version: server.version,
        },
        etag: server.version === null ? null : `"${server.version}"`,
      }),
    ),
    listMovements: vi.fn(),
    sendStockChange: vi.fn(
      (
        _scope: unknown,
        _product: string,
        _op: string,
        payload: { quantity: number },
        key: string,
      ) =>
        new Promise((resolve, reject) => {
          const answer = (outcome: "ok" | Error) => {
            if (outcome !== "ok") {
              reject(outcome);
              return;
            }
            server.counter += 1;
            server.version = `v${server.counter}`;
            server.onHand = (server.onHand ?? 0) + payload.quantity;
            resolve({
              result: {
                productId: "prod-1",
                shopId: "shop-1",
                onHand: server.onHand,
                reserved: 0,
                available: server.onHand,
                updatedAtUtc: "2026-12-18T10:00:00+00:00",
                version: server.version,
                movements: [],
              },
              etag: `"${server.version}"`,
            });
          };
          server.sends.push({ key, payload, answer });
          if (server.auto !== null) answer(server.auto);
        }),
    ),
  },
}));

const admin: ProductScope = { kind: "admin" };
const lockName = productLockName("user-1", "shop-1", "prod-1");
const slot = pendingStorageKey("user-1", admin, "prod-1", "receipts");
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;
let locks: FakeLockManager;

/**
 * One browser tab: its own instance of the stock modules (so its own in-flight requests and held locks), on the
 * shared localStorage and lock manager, with its own query cache.
 */
async function openTab() {
  vi.resetModules();
  const lifecycle = await import("./useStockOperation");
  const store = await import("./pendingOperations");
  const context = {
    userId: "user-1",
    scope: admin,
    product: { id: "prod-1", name: "Clay diya" },
    shopId: "shop-1",
    queryClient: new QueryClient({ defaultOptions: { queries: { retry: false } } }),
  };
  return {
    store,
    /** Confirms a receipt the user reviewed against `version` (the stock as this tab last read it). */
    start: (quantity = 12, version: string | null = "v1") =>
      lifecycle.startStockOperation(
        context,
        { operation: "receipts", payload: { quantity, referenceNumber: null, note: null } },
        "pack",
        version,
      ),
    retry: (key: string) => lifecycle.retryStockOperation(context, key),
    archive: (key: string) => lifecycle.archiveConflict(context, key),
  };
}

const sentKeys = () => server.sends.map((send) => send.key);
const waitForSends = (count: number) => vi.waitFor(() => expect(server.sends).toHaveLength(count));

function receiptRecord(overrides: Partial<PendingOperation> = {}): PendingOperation {
  return {
    version: 1,
    key: "6f1c2a8e-0b6d-4c37-9f43-6c0f8a3f2b11",
    userId: "user-1",
    scope: { kind: "admin" },
    productId: "prod-1",
    productName: "Clay diya",
    unit: "pack",
    status: "sending",
    createdAtUtc: "2026-12-18T10:00:00.000Z",
    operation: "receipts",
    payload: { quantity: 12, referenceNumber: "Bill 7", note: null },
    ...overrides,
  } as PendingOperation;
}

beforeEach(() => {
  window.localStorage.clear();
  server.reset();
  locks = installFakeLocks()!;
});

describe("classifyFailure", () => {
  it.each([
    ["no answer", networkFailure(), "uncertain"],
    ["a timeout", timeoutFailure(), "uncertain"],
    ["409 inventory_busy", problem(409, "inventory_busy"), "uncertain"],
    ["503 inventory_outcome_unknown", problem(503, "inventory_outcome_unknown"), "uncertain"],
    ["500", problemWithTrace(500, undefined, "trace-1"), "uncertain"],
    ["429", problem(429, "rate_limited"), "uncertain"],
    ["409 idempotency_conflict", problem(409, "idempotency_conflict"), "conflict"],
    ["400 inventory_invalid", problem(400, "inventory_invalid"), "rejected"],
    ["401", problem(401, "unauthorized"), "rejected"],
    ["403", problem(403, "forbidden"), "rejected"],
    ["404 product_not_found", problem(404, "product_not_found"), "rejected"],
    ["409 inventory_already_configured", problem(409, "inventory_already_configured"), "rejected"],
    ["409 inventory_not_configured", problem(409, "inventory_not_configured"), "rejected"],
    ["something that is not an HTTP failure", new Error("boom"), "uncertain"],
  ])("treats %s as %s", (_, error, expected) => {
    expect(classifyFailure(error)).toBe(expected);
  });
});

describe("stored requests", () => {
  it("are kept per user, scope, shop, product and operation", () => {
    const keys = new Set([
      pendingStorageKey("user-1", { kind: "admin" }, "prod-1", "receipts"),
      pendingStorageKey("user-2", { kind: "admin" }, "prod-1", "receipts"),
      pendingStorageKey("user-1", { kind: "shop", shopId: "shop-1" }, "prod-1", "receipts"),
      pendingStorageKey("user-1", { kind: "shop", shopId: "shop-2" }, "prod-1", "receipts"),
      pendingStorageKey("user-1", { kind: "admin" }, "prod-2", "receipts"),
      pendingStorageKey("user-1", { kind: "admin" }, "prod-1", "opening-stock"),
    ]);
    expect(keys.size).toBe(6);
  });

  it("hold no token or secret, only the request and safe facts", () => {
    createPending(receiptRecord());
    const stored = window.localStorage.getItem(slot)!;
    expect(Object.keys(JSON.parse(stored) as object).sort()).toEqual(
      [
        "createdAtUtc",
        "key",
        "operation",
        "payload",
        "productId",
        "productName",
        "scope",
        "status",
        "unit",
        "userId",
        "version",
      ].sort(),
    );
    expect(stored).not.toMatch(/token|bearer|authorization|password/i);
  });

  it("ignore a damaged record and one stored under another product's key", () => {
    window.localStorage.setItem(slot, "{not json");
    expect(readPending(slot)).toBeNull();
    window.localStorage.setItem(slot, JSON.stringify({ ...receiptRecord(), productId: "prod-9" }));
    expect(readPending(slot)).toBeNull();
    window.localStorage.setItem(slot, JSON.stringify({ ...receiptRecord(), key: "has space" }));
    expect(readPending(slot)).toBeNull();
  });

  it("are never overwritten or deleted by a change that names another request's key", () => {
    const stored = receiptRecord({ key: "key-of-tab-b" });
    expect(createPending(stored)).toBe("created");
    expect(createPending(receiptRecord({ key: "key-of-tab-a" }))).toBe("occupied");
    expect(updatePending(receiptRecord({ key: "key-of-tab-a", status: "uncertain" }))).toBe(false);
    expect(removePending(slot, "key-of-tab-a")).toBe(false);
    expect(readPending(slot)).toEqual(stored);

    expect(updatePending({ ...stored, status: "uncertain" })).toBe(true);
    expect(removePending(slot, "key-of-tab-b")).toBe(true);
    expect(readPending(slot)).toBeNull();
  });

  it("archive unreadable data before the slot is used again, never dropping it", () => {
    window.localStorage.setItem(slot, '{"version":2,"from":"a later portal"}');
    expect(createPending(receiptRecord())).toBe("created");
    const archived = Object.keys(window.localStorage)
      .filter((key) => key.includes("inventory-archive"))
      .map(
        (key) => JSON.parse(window.localStorage.getItem(key)!) as { reason: string; raw: string },
      );
    expect(archived).toEqual([
      expect.objectContaining({
        reason: "unreadable",
        raw: '{"version":2,"from":"a later portal"}',
      }),
    ]);
  });

  it("archive a request with its exact key, body and support reference, and no secret", () => {
    const record = receiptRecord({
      status: "conflict",
      lastFailure: { status: 409, code: "idempotency_conflict", traceId: "00-trace-1" },
    });
    expect(archivePending(record)).toBe(true);
    const [entry] = readArchive("user-1", "prod-1");
    expect(entry?.record).toEqual(record);
    expect(entry?.reason).toBe("conflict-reviewed");
    expect(window.localStorage.getItem(entry!.storageKey)).not.toMatch(/token|bearer|password/i);
    expect(readArchive("user-2", "prod-1")).toEqual([]);
  });
});

describe("one tab", () => {
  it("creates a key only after the lock is held and the stock is still as reviewed, and clears it on success", async () => {
    const tab = await openTab();
    server.auto = "ok";

    const outcome = await tab.start(12, "v1");

    expect(outcome.kind).toBe("success");
    expect(sentKeys()).toEqual([expect.stringMatching(uuid)]);
    expect(server.sends[0]!.payload).toEqual({ quantity: 12, referenceNumber: null, note: null });
    expect(readPending(slot)).toBeNull();
    expect(locks.isHeld(lockName)).toBe(false);
  });

  it.each([
    ["a timeout", timeoutFailure()],
    ["a network failure", networkFailure()],
    ["409 inventory_busy", problem(409, "inventory_busy")],
    ["503 inventory_outcome_unknown", problemWithTrace(503, "inventory_outcome_unknown", "t-503")],
    ["500", problemWithTrace(500, undefined, "t-500")],
  ])(
    "keeps the key and the exact body after %s; the retry sends both unchanged",
    async (_, failure) => {
      const tab = await openTab();
      server.auto = failure;
      expect((await tab.start(12)).kind).toBe("uncertain");
      const kept = readPending(slot)!;
      expect(kept).toMatchObject({ status: "uncertain", payload: { quantity: 12 } });
      expect(JSON.stringify(kept)).not.toContain("Exception");

      server.auto = "ok";
      expect((await tab.retry(kept.key)).kind).toBe("success");
      expect(sentKeys()).toEqual([kept.key, kept.key]);
      expect(server.sends[1]!.payload).toEqual(server.sends[0]!.payload);
      expect(readPending(slot)).toBeNull();
    },
  );

  it("refuses a new request while one is unresolved, and gives a corrected request after a refusal a new key", async () => {
    const tab = await openTab();
    server.auto = networkFailure();
    await tab.start(12);
    expect((await tab.start(5)).kind).toBe("pending-exists");
    expect(server.sends).toHaveLength(1);

    server.auto = problem(400, "inventory_invalid");
    expect((await tab.retry(readPending(slot)!.key)).kind).toBe("rejected");
    expect(readPending(slot)).toBeNull();
    server.auto = "ok";
    expect((await tab.start(5)).kind).toBe("success");
    expect(sentKeys()[2]).not.toBe(sentKeys()[0]);
  });

  it("refuses everything without Web Locks (fail closed): nothing stored, nothing sent", async () => {
    installFakeLocks(null);
    const tab = await openTab();
    expect("locks" in navigator).toBe(false);

    expect(await tab.start(12)).toEqual({ kind: "unavailable" });
    expect(readPending(slot)).toBeNull();
    createPending(receiptRecord({ status: "uncertain" }));
    expect(await tab.retry(receiptRecord().key)).toEqual({ kind: "unavailable" });
    expect(server.sends).toHaveLength(0);
  });

  it("refuses everything when localStorage cannot be written (fail closed)", async () => {
    const tab = await openTab();
    const setItem = vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new DOMException("Quota exceeded", "QuotaExceededError");
    });
    expect(await tab.start(12)).toEqual({ kind: "unavailable" });
    setItem.mockRestore();
    expect(server.sends).toHaveLength(0);
  });
});

describe("two tabs of the same user", () => {
  it("let only one of two simultaneous confirmations through", async () => {
    const tabA = await openTab();
    const tabB = await openTab();

    const [a, b] = await Promise.all([
      tabA.start(12),
      tabB.start(12),
      waitForSends(1).then(() => server.sends[0]!.answer("ok")),
    ]);

    expect([a.kind, b.kind].sort()).toEqual(["locked", "success"]);
    expect(server.sends).toHaveLength(1);
    expect(readPending(slot)).toBeNull();
  });

  it("keep the second tab from starting or resending while the first holds the lock", async () => {
    const tabA = await openTab();
    const tabB = await openTab();
    const fromA = tabA.start(12);
    await waitForSends(1);
    const stored = readPending(slot)!;
    expect(stored.status).toBe("sending");

    // Tab B sees the stored request, but may neither start a new one nor send this one in parallel.
    expect(await tabB.start(3)).toEqual({ kind: "locked" });
    expect(await tabB.retry(stored.key)).toEqual({ kind: "locked" });
    expect(await tabB.archive(stored.key)).toEqual({ kind: "locked" });
    expect(server.sends).toHaveLength(1);

    server.sends[0]!.answer("ok");
    expect((await fromA).kind).toBe("success");
    expect(locks.isHeld(lockName)).toBe(false);
  });

  it("coordinate a retry of the same request from both tabs: one send, with the original key and body", async () => {
    const tabA = await openTab();
    const tabB = await openTab();
    server.auto = timeoutFailure();
    await tabA.start(12);
    const kept = readPending(slot)!;
    server.auto = null;

    const retries = Promise.all([tabA.retry(kept.key), tabB.retry(kept.key)]);
    await waitForSends(2);
    server.sends[1]!.answer("ok");
    const outcomes = (await retries).map((outcome) => outcome.kind).sort();

    expect(outcomes).toEqual(["locked", "success"]);
    expect(sentKeys()).toEqual([kept.key, kept.key]);
    expect(server.sends[1]!.payload).toEqual(server.sends[0]!.payload);
  });

  it("let a tab resend the request of a tab that was closed while waiting, with the same key", async () => {
    const tabA = await openTab();
    void tabA.start(12); // never answered: the tab is closed while it waits
    await waitForSends(1);
    const stored = readPending(slot)!;
    expect(locks.isHeld(lockName)).toBe(true);

    const tabB = await openTab();
    expect(await tabB.retry(stored.key)).toEqual({ kind: "locked" });
    locks.forceRelease(lockName); // the browser releases the closed tab's lock
    const fromB = tabB.retry(stored.key);
    await waitForSends(2);
    server.sends[1]!.answer("ok");

    expect((await fromB).kind).toBe("success");
    expect(sentKeys()).toEqual([stored.key, stored.key]);
    expect(readPending(slot)).toBeNull();
  });

  it("let a reloaded page recover a request stored as being sent", async () => {
    createPending(receiptRecord({ status: "sending" }));
    const reloaded = await openTab();
    server.auto = "ok";

    expect((await reloaded.retry(receiptRecord().key)).kind).toBe("success");
    expect(sentKeys()).toEqual([receiptRecord().key]);
    expect(server.sends[0]!.payload).toEqual(receiptRecord().payload);
  });

  it("make a tab with an old snapshot re-check, then require a fresh confirmation before any key exists", async () => {
    const tabA = await openTab();
    const tabB = await openTab();
    server.auto = "ok";
    await tabA.start(12, "v1"); // the stock is now at v2

    const stale = await tabB.start(12, "v1"); // B's form still shows v1
    expect(stale).toMatchObject({
      kind: "stale",
      stillApplies: true,
      item: { version: "v2", onHand: 74 },
    });
    expect(server.sends).toHaveLength(1);
    expect(readPending(slot)).toBeNull();

    expect((await tabB.start(12, "v2")).kind).toBe("success");
    expect(server.sends).toHaveLength(2);
    expect(sentKeys()[1]).not.toBe(sentKeys()[0]);
  });

  it("never let one tab delete or overwrite another request's record", async () => {
    const tabA = await openTab();
    const fromA = tabA.start(12);
    await waitForSends(1);
    // Something outside the lock (an older portal, or storage edited by hand) puts another request there.
    const foreign = receiptRecord({ key: "key-of-another-request", status: "uncertain" });
    window.localStorage.setItem(slot, JSON.stringify(foreign));

    server.sends[0]!.answer(networkFailure());
    expect((await fromA).kind).toBe("uncertain");
    expect(readPending(slot)).toEqual(foreign);
  });
});

describe("key conflicts", () => {
  it("keep the request, never send it again, never make a new key, and archive it only on request", async () => {
    const tab = await openTab();
    server.auto = problemWithTrace(409, "idempotency_conflict", "00-conflict");
    expect((await tab.start(12)).kind).toBe("conflict");
    const kept = readPending(slot)!;
    expect(kept).toMatchObject({ status: "conflict", lastFailure: { traceId: "00-conflict" } });

    // Neither a resend nor a new request goes out while it is unresolved.
    expect(await tab.retry(kept.key)).toEqual({ kind: "changed" });
    expect((await tab.start(12)).kind).toBe("pending-exists");
    expect(server.sends).toHaveLength(1);

    const archived = await tab.archive(kept.key);
    expect(archived).toEqual({ kind: "archived", record: kept });
    expect(readPending(slot)).toBeNull();
    expect(readArchive("user-1", "prod-1").map((entry) => entry.record)).toEqual([kept]);
    // Archiving created no key and sent nothing.
    expect(server.sends).toHaveLength(1);
  });

  it("are not archived for a key that is no longer the stored one", async () => {
    const tab = await openTab();
    createPending(receiptRecord({ status: "conflict" }));
    expect(await tab.archive("some-other-key")).toEqual({ kind: "changed" });
    expect(readPending(slot)).not.toBeNull();
    expect(readArchive("user-1")).toEqual([]);
  });
});

it("stores the request under its own key name", () => {
  expect(storageKeyOf(receiptRecord())).toBe(slot);
});
