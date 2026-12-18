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
 * A scripted server for all four stock changes of one product, shared by every "tab" of a test as one server is.
 * It follows the rules the portal relies on: a key seen before with the same body gets the first answer and changes
 * nothing; with another body it is `409 idempotency_conflict`; units reserved for orders are never removed
 * (`409 quantity_exceeds_stock`). Requests wait for `answer` unless `auto` is set.
 */
const server = vi.hoisted(() => {
  type Answer = "ok" | Error;
  interface Received {
    operation: string;
    payload: Record<string, unknown>;
    key: string;
    answer: (outcome: Answer) => void;
  }
  const state = {
    onHand: 100 as number | null,
    reserved: 20,
    counter: 1,
    received: [] as Received[],
    /** Ledger: one entry per recorded change. */
    ledger: [] as { key: string; operation: string; delta: number }[],
    seen: new Map<string, { body: string; result: unknown }>(),
    auto: null as Answer | null,
    reset() {
      state.onHand = 100;
      state.reserved = 20;
      state.counter = 1;
      state.received = [];
      state.ledger = [];
      state.seen = new Map();
      state.auto = null;
    },
    version() {
      return state.onHand === null ? null : `v${state.counter}`;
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
      ) =>
        new Promise((resolve, reject) => {
          const apply = (): unknown => {
            const body = JSON.stringify({ operation, payload });
            const earlier = server.seen.get(key);
            if (earlier) {
              if (earlier.body !== body) throw problemError(409, "idempotency_conflict");
              return earlier.result;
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
            const result = {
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
            };
            server.seen.set(key, { body, result });
            return result;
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
          server.received.push({ operation, payload, key, answer });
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
} satisfies Record<string, OperationRequest>;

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
  (["opening-stock", "receipts", "adjustments", "write-offs"] as const).filter(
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

  it("use one lock for all four operations: while one is sent, no other can start, resend or archive", async () => {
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
    for (const request of [requests.receipt, requests.adjustment, requests.writeOff]) {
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
    for (const request of [requests.receipt, requests.adjustment, requests.writeOff]) {
      expect(await tab.start(request)).toEqual({ kind: "unavailable" });
    }
    expect(server.received).toHaveLength(0);
    expect(localStorage.length).toBe(0);
  });
});
