import { QueryClient } from "@tanstack/react-query";

import type { ProductScope } from "@/features/catalog/types";
import type { FakeLockManager } from "@/test/fakeLocks";
import { installFakeLocks } from "@/test/fakeLocks";

import { pendingStorageKey, readArchive, readPending } from "./pendingOperations";
import { productLockName } from "./productLock";
import { networkFailure, problem } from "./testErrors";
import type { StockOperation } from "./types";
import type { OperationRequest } from "./useStockOperation";

/**
 * A scripted server for all five stock changes of one product, shared by every "tab" of a test as one server is.
 * It follows the rules the portal relies on: a key seen before with the same body gets the first answer and changes
 * nothing; with another body it is `409 idempotency_conflict`; units reserved for orders are never removed
 * (`409 quantity_exceeds_stock`). A count is looked up by its key first and only then checked against If-Match
 * (`412 version_mismatch`); If-Match is not part of its fingerprint; a count without a difference keeps the
 * version and writes no movement (doc 28 §13.2, §19.8). Requests wait for `answer` unless `auto` is set.
 */
const server = vi.hoisted(() => {
  type Answer = "ok" | Error;
  interface Received {
    operation: string;
    payload: Record<string, unknown>;
    key: string;
    ifMatch: string | undefined;
    answer: (outcome: Answer) => void;
  }
  const state = {
    onHand: 100 as number | null,
    reserved: 20,
    counter: 1,
    received: [] as Received[],
    /** Ledger: one entry per recorded change. */
    ledger: [] as { key: string; operation: string; delta: number }[],
    /** Count records, also those without a difference (which write no ledger entry). */
    counts: [] as { key: string; counted: number; difference: number }[],
    seen: new Map<string, { body: string; result: unknown }>(),
    auto: null as Answer | null,
    reset() {
      state.onHand = 100;
      state.reserved = 20;
      state.counter = 1;
      state.received = [];
      state.ledger = [];
      state.counts = [];
      state.seen = new Map();
      state.auto = null;
    },
    version() {
      return state.onHand === null ? null : `v${state.counter}`;
    },
    /** A change made by someone else (another user), which moves the version. */
    changeElsewhere(delta: number) {
      state.onHand = (state.onHand ?? 0) + delta;
      state.counter += 1;
    },
  };
  return state;
});

function problemError(status: number, code: string): Error {
  return problem(status, code);
}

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
          reserved: server.onHand === null ? null : server.reserved,
          available: server.onHand === null ? null : server.onHand - server.reserved,
          shortage: server.onHand === null ? null : 0,
          unit: server.onHand === null ? null : "pack",
          stockStatus: server.onHand === null ? "not_configured" : "in_stock",
          lowStockThreshold: null,
          trackingMode: "none",
          updatedAtUtc: null,
          version: server.version(),
        },
        etag: server.version() === null ? null : `"${server.version()}"`,
      }),
    ),
    listMovements: vi.fn(),
    sendStockChange: vi.fn(
      (
        _scope: unknown,
        _product: string,
        operation: string,
        payload: Record<string, unknown>,
        key: string,
        ifMatch?: string,
      ) =>
        new Promise((resolve, reject) => {
          const apply = (): unknown => {
            const body = JSON.stringify({ operation, payload });
            const earlier = server.seen.get(key);
            if (earlier) {
              if (earlier.body !== body) throw problemError(409, "idempotency_conflict");
              return earlier.result;
            }
            const result = (onHand: number) => ({
              result: {
                productId: "prod-1",
                shopId: "shop-1",
                onHand,
                reserved: server.reserved,
                available: onHand - server.reserved,
                updatedAtUtc: "2026-12-18T10:00:00+00:00",
                version: server.version(),
                movements: [],
              },
              etag: `"${server.version()}"`,
            });
            if (operation === "stock-count") {
              if (ifMatch === undefined) throw problemError(428, "precondition_required");
              if (server.onHand === null) throw problemError(409, "inventory_not_configured");
              if (ifMatch !== `"${server.version()}"`) throw problemError(412, "version_mismatch");
              const counted = payload.countedQuantity as number;
              if (counted < server.reserved) throw problemError(409, "quantity_exceeds_stock");
              const difference = counted - server.onHand;
              if (difference !== 0) {
                server.onHand = counted;
                server.counter += 1;
                server.ledger.push({ key, operation, delta: difference });
              }
              server.counts.push({ key, counted, difference });
              const answered = result(counted);
              server.seen.set(key, { body, result: answered });
              return answered;
            }
            const delta =
              operation === "opening-stock" || operation === "receipts"
                ? (payload.quantity as number)
                : operation === "adjustments"
                  ? (payload.quantityChange as number)
                  : -(payload.quantity as number);
            if (operation === "opening-stock") {
              if (server.onHand !== null) throw problemError(409, "inventory_already_configured");
              server.onHand = 0;
            } else if (server.onHand === null) {
              throw problemError(409, "inventory_not_configured");
            }
            const onHand = server.onHand + delta;
            if (delta < 0 && onHand < server.reserved) {
              throw problemError(409, "quantity_exceeds_stock");
            }
            server.onHand = onHand;
            server.counter += 1;
            server.ledger.push({ key, operation, delta });
            const answered = result(onHand);
            server.seen.set(key, { body, result: answered });
            return answered;
          };
          const answer = (outcome: "ok" | Error) => {
            if (outcome !== "ok") {
              // A lost answer: the change may still have been recorded (here: it was).
              try {
                apply();
              } catch {
                // nothing recorded
              }
              reject(outcome);
              return;
            }
            try {
              resolve(apply());
            } catch (error) {
              reject(error instanceof Error ? error : new Error(String(error)));
            }
          };
          server.received.push({ operation, payload, key, ifMatch, answer });
          if (server.auto !== null) answer(server.auto);
        }),
    ),
  },
}));

const admin: ProductScope = { kind: "admin" };
const lockName = productLockName("user-1", "shop-1", "prod-1");
const slot = (operation: StockOperation) => pendingStorageKey("user-1", admin, "prod-1", operation);
let locks: FakeLockManager;

const requests = {
  receipt: { operation: "receipts", payload: { quantity: 12, referenceNumber: null, note: null } },
  adjustment: {
    operation: "adjustments",
    payload: { quantityChange: -3, reason: "lost", note: null },
  },
  writeOff: {
    operation: "write-offs",
    payload: { type: "damage", quantity: 5, reason: "broken", note: null },
  },
  opening: {
    operation: "opening-stock",
    payload: { unit: "pack", quantity: 10, lowStockThreshold: null, note: null },
  },
  count: {
    operation: "stock-count",
    payload: { countedQuantity: 96, note: "Four packs missing" },
  },
} satisfies Record<string, OperationRequest>;

/** A count that finds exactly the recorded 100 packs. */
const zeroCount: OperationRequest = {
  operation: "stock-count",
  payload: { countedQuantity: 100, note: null },
};

/**
 * One browser tab: its own instance of the stock modules (its own in-flight requests and held locks) on the shared
 * localStorage and lock manager, with its own query cache.
 */
async function openTab() {
  vi.resetModules();
  const lifecycle = await import("./useStockOperation");
  const context = {
    userId: "user-1",
    scope: admin,
    product: { id: "prod-1", name: "Clay diya" },
    shopId: "shop-1",
    queryClient: new QueryClient({ defaultOptions: { queries: { retry: false } } }),
  };
  return {
    start: (request: OperationRequest, version: string | null = "v1") =>
      lifecycle.startStockOperation(context, request, "pack", version),
    retry: (key: string) => lifecycle.retryStockOperation(context, key),
    archive: (key: string) => lifecycle.archiveConflict(context, key),
  };
}

const waitForReceived = (count: number) =>
  vi.waitFor(() => expect(server.received).toHaveLength(count));
const storedSlots = () =>
  (["opening-stock", "receipts", "adjustments", "write-offs", "stock-count"] as const).filter(
    (operation) => readPending(slot(operation)) !== null,
  );

beforeEach(() => {
  window.localStorage.clear();
  server.reset();
  locks = installFakeLocks()!;
});

describe("two tabs, different operations on the same product", () => {
  it.each([
    ["an adjustment and a receipt", requests.adjustment, requests.receipt],
    ["a write-off and an adjustment", requests.writeOff, requests.adjustment],
    ["a receipt and a write-off", requests.receipt, requests.writeOff],
  ])("let only one of %s through at the same time", async (_, first, second) => {
    const tabA = await openTab();
    const tabB = await openTab();

    const [a, b] = await Promise.all([
      tabA.start(first),
      tabB.start(second),
      waitForReceived(1).then(() => server.received[0]!.answer("ok")),
    ]);

    expect([a.kind, b.kind].sort()).toEqual(["locked", "success"]);
    expect(server.received).toHaveLength(1);
    expect(server.ledger).toHaveLength(1);
    expect(storedSlots()).toEqual([]);
    expect(locks.isHeld(lockName)).toBe(false);
  });

  it("use one lock for all five operations: while one is sent, no other can start, resend or archive", async () => {
    const tabA = await openTab();
    const tabB = await openTab();
    const fromA = tabA.start(requests.adjustment);
    await waitForReceived(1);
    const stored = readPending(slot("adjustments"))!;

    for (const request of Object.values(requests)) {
      expect(
        await tabB.start(request, request.operation === "opening-stock" ? null : "v1"),
      ).toEqual({ kind: "locked" });
    }
    expect(await tabB.retry(stored.key)).toEqual({ kind: "locked" });
    expect(await tabB.archive(stored.key)).toEqual({ kind: "locked" });
    expect(server.received).toHaveLength(1);

    server.received[0]!.answer("ok");
    expect((await fromA).kind).toBe("success");
    expect(server.onHand).toBe(97);
  });

  it("let no tab start any operation while another operation's request is unresolved", async () => {
    const tabA = await openTab();
    server.auto = networkFailure();
    expect((await tabA.start(requests.writeOff)).kind).toBe("uncertain");
    server.auto = "ok";

    const tabB = await openTab();
    for (const request of [
      requests.receipt,
      requests.adjustment,
      requests.writeOff,
      requests.count,
    ]) {
      // The version is current: only the unresolved write-off stands in the way.
      expect(await tabB.start(request, server.version())).toEqual({ kind: "pending-exists" });
    }
    expect(server.received).toHaveLength(1);
    expect(storedSlots()).toEqual(["write-offs"]);
  });

  it("resend another tab's write-off with its original key and exact body, recording it once", async () => {
    const tabA = await openTab();
    server.auto = networkFailure(); // the change is recorded, the answer is lost
    await tabA.start(requests.writeOff);
    const kept = readPending(slot("write-offs"))!;
    expect(server.ledger).toHaveLength(1);

    const tabB = await openTab();
    server.auto = "ok";
    expect((await tabB.retry(kept.key)).kind).toBe("success");
    expect(server.received.map((request) => request.key)).toEqual([kept.key, kept.key]);
    expect(server.received[1]!.payload).toEqual(server.received[0]!.payload);
    expect(server.received[1]!.payload).toStrictEqual(requests.writeOff.payload);
    // Recorded once: the repetition got the first answer.
    expect(server.ledger).toHaveLength(1);
    expect(server.onHand).toBe(95);
    expect(storedSlots()).toEqual([]);
  });

  it("coordinate a retry of the same adjustment from both tabs: one send", async () => {
    const tabA = await openTab();
    const tabB = await openTab();
    server.auto = problem(409, "inventory_busy");
    await tabA.start(requests.adjustment);
    const kept = readPending(slot("adjustments"))!;
    server.auto = null;

    const retries = Promise.all([tabA.retry(kept.key), tabB.retry(kept.key)]);
    await waitForReceived(2);
    server.received[1]!.answer("ok");
    expect((await retries).map((outcome) => outcome.kind).sort()).toEqual(["locked", "success"]);
    expect(server.received.map((request) => request.key)).toEqual([kept.key, kept.key]);
  });

  it("release the lock of a tab closed while waiting, so another tab can resend its request", async () => {
    const tabA = await openTab();
    void tabA.start(requests.adjustment); // never answered: the tab is closed
    await waitForReceived(1);
    const stored = readPending(slot("adjustments"))!;

    const tabB = await openTab();
    expect(await tabB.start(requests.receipt)).toEqual({ kind: "locked" });
    locks.forceRelease(lockName);
    // Still blocked, now by the unresolved request itself, not the lock.
    expect(await tabB.start(requests.receipt)).toEqual({ kind: "pending-exists" });
    server.auto = "ok";
    expect((await tabB.retry(stored.key)).kind).toBe("success");
    expect(server.received.map((request) => request.key)).toEqual([stored.key, stored.key]);
    expect(server.ledger).toHaveLength(1);
  });

  it("make a tab whose confirmation is older than another tab's change confirm again, without a key", async () => {
    const tabA = await openTab();
    const tabB = await openTab();
    server.auto = "ok";
    await tabA.start(requests.receipt, "v1"); // now v2, 112 on hand

    const stale = await tabB.start(requests.writeOff, "v1");
    expect(stale).toMatchObject({ kind: "stale", stillApplies: true, item: { onHand: 112 } });
    expect(server.received).toHaveLength(1);
    expect(storedSlots()).toEqual([]);

    expect((await tabB.start(requests.writeOff, "v2")).kind).toBe("success");
    expect(server.onHand).toBe(107);
  });

  it("drop a write-off the server refuses for reserved stock: nothing kept, a corrected one gets a new key", async () => {
    const tab = await openTab();
    server.auto = "ok";
    const tooMuch: OperationRequest = {
      operation: "write-offs",
      payload: { type: "damage", quantity: 81, reason: "damaged", note: null },
    };
    const refused = await tab.start(tooMuch);
    expect(refused.kind).toBe("rejected");
    expect(storedSlots()).toEqual([]);
    expect(server.onHand).toBe(100);

    const all: OperationRequest = {
      operation: "write-offs",
      payload: { type: "damage", quantity: 80, reason: "damaged", note: null },
    };
    expect((await tab.start(all)).kind).toBe("success");
    expect(server.onHand).toBe(20);
    expect(new Set(server.received.map((request) => request.key)).size).toBe(2);
  });

  it("archive another tab's adjustment conflict only from one tab, keeping key, body and reference", async () => {
    const tabA = await openTab();
    server.auto = problem(409, "idempotency_conflict");
    expect((await tabA.start(requests.adjustment)).kind).toBe("conflict");
    const original = readPending(slot("adjustments"))!;
    expect(original.status).toBe("conflict");
    // A conflict is never sent again.
    expect(await tabA.retry(original.key)).toEqual({ kind: "changed" });

    const tabB = await openTab();
    const [a, b] = await Promise.all([tabA.archive(original.key), tabB.archive(original.key)]);
    expect([a.kind, b.kind].sort()).toEqual(["archived", "locked"]);
    expect(readArchive("user-1", "prod-1").map((entry) => entry.record)).toEqual([original]);
    expect(storedSlots()).toEqual([]);
    expect(await tabB.archive(original.key)).toEqual({ kind: "changed" });
    expect(server.received).toHaveLength(1);
  });

  it("never let one tab remove or overwrite another tab's record of another operation", async () => {
    const tabA = await openTab();
    const fromA = tabA.start(requests.adjustment);
    await waitForReceived(1);
    // Something outside the lock puts a different request into the adjustment slot.
    const foreign = {
      ...readPending(slot("adjustments"))!,
      key: "key-of-another-request",
      status: "uncertain" as const,
    };
    window.localStorage.setItem(slot("adjustments"), JSON.stringify(foreign));

    server.received[0]!.answer("ok");
    expect((await fromA).kind).toBe("success");
    // The success removed nothing that was not its own record.
    expect(readPending(slot("adjustments"))).toEqual(foreign);
  });

  it("fail closed without Web Locks for every operation", async () => {
    installFakeLocks(null);
    const tab = await openTab();
    for (const request of [
      requests.receipt,
      requests.adjustment,
      requests.writeOff,
      requests.count,
    ]) {
      expect(await tab.start(request)).toEqual({ kind: "unavailable" });
    }
    expect(server.received).toHaveLength(0);
    expect(localStorage.length).toBe(0);
  });
});

describe("two tabs, a physical stock count and another operation on the same product", () => {
  it.each([
    ["a count and a receipt", requests.count, requests.receipt],
    ["an adjustment and a count", requests.adjustment, requests.count],
    ["a count and a write-off", requests.count, requests.writeOff],
    ["two counts", requests.count, zeroCount],
  ])("let only one of %s through at the same time", async (_, first, second) => {
    const tabA = await openTab();
    const tabB = await openTab();

    const [a, b] = await Promise.all([
      tabA.start(first),
      tabB.start(second),
      waitForReceived(1).then(() => server.received[0]!.answer("ok")),
    ]);

    expect([a.kind, b.kind].sort()).toEqual(["locked", "success"]);
    expect(server.received).toHaveLength(1);
    expect(storedSlots()).toEqual([]);
    expect(locks.isHeld(lockName)).toBe(false);
  });

  it("let a count wait for opening stock set in another tab, then count against the new version", async () => {
    server.onHand = null;
    server.reserved = 0;
    const tabA = await openTab();
    const tabB = await openTab();
    const opening = tabA.start(requests.opening, null);
    await waitForReceived(1);
    // The count was reviewed before; the lock keeps it out while the opening stock is sent.
    expect(await tabB.start(requests.count, "v1")).toEqual({ kind: "locked" });
    server.received[0]!.answer("ok");
    expect((await opening).kind).toBe("success"); // 10 packs, v2

    server.auto = "ok";
    expect(await tabB.start(zeroCount, "v1")).toMatchObject({
      kind: "stale",
      stillApplies: true,
      item: { onHand: 10, version: "v2" },
    });
    const recount: OperationRequest = {
      operation: "stock-count",
      payload: { countedQuantity: 10, note: null },
    };
    expect((await tabB.start(recount, "v2")).kind).toBe("success");
    expect(server.received.map((request) => request.ifMatch)).toEqual([undefined, '"v2"']);
  });

  it("send the count with the version it was counted against, read under the lock", async () => {
    const tab = await openTab();
    server.auto = "ok";
    const outcome = await tab.start(requests.count, "v1");
    expect(outcome.kind).toBe("success");
    expect(server.received[0]).toMatchObject({
      operation: "stock-count",
      payload: { countedQuantity: 96, note: "Four packs missing" },
      ifMatch: '"v1"',
    });
    expect(server.onHand).toBe(96);
    expect(server.version()).toBe("v2");
    expect(server.ledger).toEqual([
      { key: server.received[0]!.key, operation: "stock-count", delta: -4 },
    ]);
  });

  it("record several counts without a difference with different keys at the same version", async () => {
    const tabA = await openTab();
    const tabB = await openTab();
    server.auto = "ok";
    expect((await tabA.start(zeroCount, "v1")).kind).toBe("success");
    // Nothing changed, so the version is still the one both tabs reviewed.
    expect(server.version()).toBe("v1");
    expect((await tabB.start(zeroCount, "v1")).kind).toBe("success");
    expect((await tabA.start(zeroCount, "v1")).kind).toBe("success");

    expect(server.counts.map((count) => count.difference)).toEqual([0, 0, 0]);
    expect(new Set(server.received.map((request) => request.key)).size).toBe(3);
    expect(server.received.map((request) => request.ifMatch)).toEqual(['"v1"', '"v1"', '"v1"']);
    expect(server.ledger).toEqual([]);
    expect(server.version()).toBe("v1");
    expect(storedSlots()).toEqual([]);
  });

  it("recover a count whose answer was lost from another tab: same key, body and If-Match, recorded once", async () => {
    const tabA = await openTab();
    server.auto = networkFailure(); // recorded (now v2, 96 on hand), answer lost
    expect((await tabA.start(requests.count, "v1")).kind).toBe("uncertain");
    const kept = readPending(slot("stock-count"))!;
    expect(kept).toMatchObject({
      operation: "stock-count",
      payload: requests.count.payload,
      ifMatch: '"v1"',
      status: "uncertain",
    });
    expect(server.version()).toBe("v2");

    const tabB = await openTab();
    server.auto = "ok";
    // No version check stands in the way: the stored If-Match is stale, and the server answers from the key.
    const outcome = await tabB.retry(kept.key);
    expect(outcome.kind).toBe("success");
    expect(server.received.map(({ key, ifMatch, payload }) => ({ key, ifMatch, payload }))).toEqual(
      [
        { key: kept.key, ifMatch: '"v1"', payload: requests.count.payload },
        { key: kept.key, ifMatch: '"v1"', payload: requests.count.payload },
      ],
    );
    expect(server.counts).toHaveLength(1);
    expect(server.ledger).toHaveLength(1);
    expect(server.onHand).toBe(96);
    expect(storedSlots()).toEqual([]);
  });

  it("end a count with 412 when the stock moved and it was never recorded: no new key, no resend", async () => {
    const tab = await openTab();
    const fromTab = tab.start(requests.count, "v1");
    await waitForReceived(1);
    // Someone else changes the stock first; this count then fails with an open outcome (503) without being recorded.
    server.changeElsewhere(5); // 105 on hand, v2
    server.received[0]!.answer(problem(503, "inventory_outcome_unknown"));
    expect((await fromTab).kind).toBe("uncertain");
    const kept = readPending(slot("stock-count"))!;
    expect(server.counts).toEqual([]); // the scripted server refused it with 412 behind the lost answer

    server.auto = "ok";
    const retried = await tab.retry(kept.key);
    expect(retried.kind).toBe("rejected");
    expect(server.received.map((request) => [request.key, request.ifMatch])).toEqual([
      [kept.key, '"v1"'],
      [kept.key, '"v1"'],
    ]);
    // Nothing is kept and nothing is sent by itself: the user counts again, against the new figures.
    expect(storedSlots()).toEqual([]);
    expect(server.received).toHaveLength(2);
    expect(server.counts).toEqual([]);
  });

  it("make a count reviewed before another tab's change confirm again, without a key", async () => {
    const tabA = await openTab();
    const tabB = await openTab();
    server.auto = "ok";
    await tabA.start(requests.receipt, "v1"); // 112 on hand, v2

    expect(await tabB.start(requests.count, "v1")).toMatchObject({
      kind: "stale",
      stillApplies: true,
      item: { onHand: 112, version: "v2" },
    });
    expect(server.received).toHaveLength(1);
    expect(storedSlots()).toEqual([]);
    expect((await tabB.start(requests.count, "v2")).kind).toBe("success");
    expect(server.received[1]!.ifMatch).toBe('"v2"');
  });

  it("release the lock of a tab closed while its count was sent, so another tab resends it unchanged", async () => {
    const tabA = await openTab();
    void tabA.start(requests.count); // never answered: the tab is closed
    await waitForReceived(1);
    const stored = readPending(slot("stock-count"))!;

    const tabB = await openTab();
    expect(await tabB.start(requests.receipt)).toEqual({ kind: "locked" });
    locks.forceRelease(lockName);
    expect(await tabB.start(requests.receipt)).toEqual({ kind: "pending-exists" });
    server.auto = "ok";
    expect((await tabB.retry(stored.key)).kind).toBe("success");
    expect(server.received.map((request) => [request.key, request.ifMatch])).toEqual([
      [stored.key, '"v1"'],
      [stored.key, '"v1"'],
    ]);
    expect(server.counts).toHaveLength(1);
  });

  it("archive a count's key conflict once, keeping key, body and If-Match, without a new key", async () => {
    const tabA = await openTab();
    server.auto = problem(409, "idempotency_conflict");
    expect((await tabA.start(zeroCount)).kind).toBe("conflict");
    const original = readPending(slot("stock-count"))!;
    expect(await tabA.retry(original.key)).toEqual({ kind: "changed" });

    const tabB = await openTab();
    const [a, b] = await Promise.all([tabA.archive(original.key), tabB.archive(original.key)]);
    expect([a.kind, b.kind].sort()).toEqual(["archived", "locked"]);
    const [archived] = readArchive("user-1", "prod-1");
    expect(archived?.record).toEqual(original);
    expect(archived?.record).toMatchObject({ key: original.key, ifMatch: '"v1"' });
    expect(storedSlots()).toEqual([]);
    expect(server.received).toHaveLength(1);
  });

  it("never let a count's answer remove another request's record in its slot", async () => {
    const tabA = await openTab();
    const fromA = tabA.start(requests.count);
    await waitForReceived(1);
    const foreign = {
      ...readPending(slot("stock-count"))!,
      key: "key-of-another-request",
      status: "uncertain" as const,
    };
    window.localStorage.setItem(slot("stock-count"), JSON.stringify(foreign));

    server.received[0]!.answer("ok");
    expect((await fromA).kind).toBe("success");
    expect(readPending(slot("stock-count"))).toEqual(foreign);
  });

  it("drop a count below the reserved units: nothing kept; exactly the reserved units are counted", async () => {
    const tab = await openTab();
    server.auto = "ok";
    const below: OperationRequest = {
      operation: "stock-count",
      payload: { countedQuantity: 19, note: "Short" },
    };
    expect((await tab.start(below)).kind).toBe("rejected");
    expect(storedSlots()).toEqual([]);
    const exact: OperationRequest = {
      operation: "stock-count",
      payload: { countedQuantity: 20, note: "Only the reserved packs are left" },
    };
    expect((await tab.start(exact)).kind).toBe("success");
    expect(server.onHand).toBe(20);
  });

  it("start no count where site storage cannot be written", async () => {
    const tab = await openTab();
    const setItem = vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new Error("QuotaExceededError");
    });
    try {
      expect(await tab.start(requests.count)).toEqual({ kind: "unavailable" });
    } finally {
      setItem.mockRestore();
    }
    expect(server.received).toHaveLength(0);
  });
});
