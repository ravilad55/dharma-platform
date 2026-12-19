import { useMemo, useSyncExternalStore } from "react";
import { z } from "zod";

import type { ProductScope } from "@/features/catalog/types";

import {
  type AdjustmentRequest,
  decreaseReasons,
  increaseReasons,
  type StockCountRequest,
  type StockOperation,
  stockOperations,
  type WriteOffRequest,
  writeOffReasons,
  writeOffTypes,
} from "./types";

/**
 * Stock changes whose outcome is not known yet, kept in the browser's localStorage so that they survive
 * closing the drawer and reloading the page (doc 28 §11: an unanswered request may have been saved, so it is
 * only ever repeated with the same Idempotency-Key and exactly the same body).
 *
 * A record holds the key, the exact body, the operation, the product, the scope and the user it belongs to,
 * for a stock count the If-Match it was first sent with, and the safe facts of the last failure (status, code,
 * trace id). It never holds a token or other secret.
 * It is removed only when the server confirms the change, or answers definitively that nothing was saved, or
 * (for a key conflict) after the user reviewed it, and then only into the archive below.
 *
 * Every change of a stored record names the Idempotency-Key it expects to find, so a tab can never overwrite or
 * delete another request's record; the product lock (productLock.ts) keeps tabs from racing in the first place.
 * Without a usable localStorage no stock change is started at all: a key that cannot survive a reload is not safe.
 */
export type PendingStatus = "sending" | "uncertain" | "conflict";

const rootPrefix = "dharma-admin:inventory-";
const storagePrefix = `${rootPrefix}pending:v1:`;
const archivePrefix = `${rootPrefix}archive:v1:`;

/** The visible-ASCII rule of the server for Idempotency-Key (doc 28 §13.2), so a corrupted record is never sent. */
const idempotencyKey = z.string().regex(/^[\x21-\x2b\x2d-\x7e]{1,100}$/);
const wholeNumber = z.number().int().nonnegative();

const openingStockPayload = z
  .object({
    unit: z.enum(["piece", "pack"]),
    quantity: wholeNumber,
    lowStockThreshold: wholeNumber.nullable(),
    note: z.string().nullable(),
  })
  .strict();

const receiptPayload = z
  .object({
    quantity: wholeNumber,
    referenceNumber: z.string().nullable(),
    note: z.string().nullable(),
  })
  .strict();

const maxQuantity = 1_000_000;

/** A change that adds (above 0) or removes units, with a reason that fits its direction. */
const adjustmentPayload = z
  .object({
    quantityChange: z.number().int().min(-maxQuantity).max(maxQuantity),
    reason: z.enum(["found", "lost", "returned_to_supplier", "entry_error", "other"]),
    note: z.string().nullable(),
  })
  .strict()
  .refine(
    ({ quantityChange, reason }) =>
      quantityChange > 0
        ? (increaseReasons as readonly string[]).includes(reason)
        : quantityChange < 0 && (decreaseReasons as readonly string[]).includes(reason),
    "The reason does not fit the direction of the change.",
  ) satisfies z.ZodType<AdjustmentRequest>;

/** Damage or wastage, with a reason of that type. */
const writeOffPayload = z
  .object({
    type: z.enum(writeOffTypes),
    quantity: z.number().int().min(1).max(maxQuantity),
    reason: z.enum([...writeOffReasons.damage, ...writeOffReasons.wastage]),
    note: z.string().nullable(),
  })
  .strict()
  .refine(
    ({ type, reason }) => (writeOffReasons[type] as readonly string[]).includes(reason),
    "The reason does not fit the type of the write-off.",
  ) satisfies z.ZodType<WriteOffRequest>;

/** The quantity physically counted: 0 (an empty shelf) is a count like any other. */
const stockCountPayload = z
  .object({
    countedQuantity: z.number().int().min(0).max(maxQuantity),
    note: z.string().nullable(),
  })
  .strict() satisfies z.ZodType<StockCountRequest>;

/**
 * The If-Match a count was first sent with: the version it was counted against, quoted as the server's ETag. A
 * retry sends exactly this value again, never a newer one, so that the server can answer it from the key.
 */
const ifMatchValue = z.string().regex(/^(W\/)?"[\x21\x23-\x7e]{1,200}"$/);

/** Whether an If-Match value can be stored with a count (a quoted entity tag, optionally weak). */
export function isStorableIfMatch(value: string): boolean {
  return ifMatchValue.safeParse(value).success;
}

const recordBase = {
  version: z.literal(1),
  key: idempotencyKey,
  userId: z.string().min(1),
  scope: z.discriminatedUnion("kind", [
    z.object({ kind: z.literal("admin") }).strict(),
    z.object({ kind: z.literal("shop"), shopId: z.string().min(1) }).strict(),
  ]),
  productId: z.string().min(1),
  /** For the notice only: the product as the user saw it when confirming. */
  productName: z.string(),
  /** The unit of the change: chosen for opening stock, the product's for every other operation. */
  unit: z.string(),
  status: z.enum(["sending", "uncertain", "conflict"]),
  createdAtUtc: z.string(),
  lastFailure: z
    .object({
      status: z.number().int().optional(),
      code: z.string().max(100).optional(),
      traceId: z.string().max(200).optional(),
    })
    .strict()
    .optional(),
};

const pendingRecord = z.discriminatedUnion("operation", [
  z
    .object({ ...recordBase, operation: z.literal("opening-stock"), payload: openingStockPayload })
    .strict(),
  z.object({ ...recordBase, operation: z.literal("receipts"), payload: receiptPayload }).strict(),
  z
    .object({ ...recordBase, operation: z.literal("adjustments"), payload: adjustmentPayload })
    .strict(),
  z
    .object({ ...recordBase, operation: z.literal("write-offs"), payload: writeOffPayload })
    .strict(),
  z
    .object({
      ...recordBase,
      operation: z.literal("stock-count"),
      payload: stockCountPayload,
      ifMatch: ifMatchValue,
    })
    .strict(),
]);

export type PendingOperation = z.infer<typeof pendingRecord>;
export type PendingFailure = NonNullable<PendingOperation["lastFailure"]>;

/** Every operation shares the product's slots, so one unresolved change of any kind locks them all. */
const operations: readonly StockOperation[] = stockOperations;

function scopePart(scope: ProductScope): string {
  return scope.kind === "admin" ? "admin" : `shop:${encodeURIComponent(scope.shopId)}`;
}

function keyOf(userId: string, scopeId: string, productId: string, operation: StockOperation) {
  return `${storagePrefix}${encodeURIComponent(userId)}:${scopeId}:${encodeURIComponent(productId)}:${operation}`;
}

/** One record per user, scope, shop, product and operation. */
export function pendingStorageKey(
  userId: string,
  scope: ProductScope,
  productId: string,
  operation: StockOperation,
): string {
  return keyOf(userId, scopePart(scope), productId, operation);
}

export function storageKeyOf(record: PendingOperation): string {
  return pendingStorageKey(record.userId, record.scope, record.productId, record.operation);
}

const listeners = new Set<() => void>();
/** Requests of this page that have not been answered yet: a stored "sending" without one here is not ours. */
const inFlight = new Set<string>();

function readRaw(storageKey: string): string | null {
  try {
    return window.localStorage.getItem(storageKey);
  } catch {
    return null;
  }
}

function notify() {
  for (const listener of listeners) listener();
}

/** Whether localStorage can be written and read back here (it can be blocked or full). */
export function storageUsable(): boolean {
  const probe = `${rootPrefix}probe`;
  try {
    window.localStorage.setItem(probe, "1");
    const ok = window.localStorage.getItem(probe) === "1";
    window.localStorage.removeItem(probe);
    return ok;
  } catch {
    return false;
  }
}

function parseRecord(raw: string): PendingOperation | null {
  try {
    const parsed = pendingRecord.safeParse(JSON.parse(raw));
    return parsed.success ? parsed.data : null;
  } catch {
    return null;
  }
}

export function readPending(storageKey: string): PendingOperation | null {
  const raw = readRaw(storageKey);
  if (raw === null) return null;
  const record = parseRecord(raw);
  // A record that does not belong under this key is not used: it could send another request's body.
  return record !== null && storageKeyOf(record) === storageKey ? record : null;
}

function setRaw(storageKey: string, raw: string): boolean {
  try {
    window.localStorage.setItem(storageKey, raw);
    return window.localStorage.getItem(storageKey) === raw;
  } catch {
    return false;
  }
}

export type CreateResult = "created" | "occupied" | "storage-failed";

/**
 * Stores a new request, only into an empty slot. A readable record of another request is never replaced. Data
 * that cannot be read as a record is archived as it is before the slot is used, so nothing is lost silently.
 */
export function createPending(record: PendingOperation): CreateResult {
  // A record that could not be read back would hide its own request: such a request is never started.
  if (!pendingRecord.safeParse(record).success) return "storage-failed";
  const storageKey = storageKeyOf(record);
  const raw = readRaw(storageKey);
  if (raw !== null) {
    if (readPending(storageKey) !== null) return "occupied";
    if (!archiveRaw(record.userId, raw)) return "storage-failed";
  }
  const ok = setRaw(storageKey, JSON.stringify(record));
  notify();
  return ok ? "created" : "storage-failed";
}

/** Replaces the stored record only if it is still the same request (same Idempotency-Key). */
export function updatePending(record: PendingOperation): boolean {
  const storageKey = storageKeyOf(record);
  if (readPending(storageKey)?.key !== record.key) return false;
  const ok = setRaw(storageKey, JSON.stringify(record));
  notify();
  return ok;
}

/** Deletes the stored record only if it is still the request with this Idempotency-Key. */
export function removePending(storageKey: string, key: string): boolean {
  if (readPending(storageKey)?.key !== key) return false;
  try {
    window.localStorage.removeItem(storageKey);
  } catch {
    return false;
  }
  notify();
  return readRaw(storageKey) === null;
}

export function isInFlight(storageKey: string): boolean {
  return inFlight.has(storageKey);
}

/** Marks a request as running in this page; returns false if one with this record already is. */
export function beginFlight(storageKey: string): boolean {
  if (inFlight.has(storageKey)) return false;
  inFlight.add(storageKey);
  notify();
  return true;
}

export function endFlight(storageKey: string): void {
  inFlight.delete(storageKey);
  notify();
}

// ---- Archive -----------------------------------------------------------------------------------------------
// Each entry has a key of its own, so adding one never rewrites another. Entries are never deleted by the portal.

const archiveEntry = z
  .object({
    version: z.literal(1),
    archivedAtUtc: z.string(),
    reason: z.enum(["conflict-reviewed", "unreadable"]),
    userId: z.string().min(1),
    /** The request exactly as it was stored: key, body and support reference included. */
    record: pendingRecord.optional(),
    /** Stored data that could not be read as a request, kept as it was. */
    raw: z.string().optional(),
  })
  .strict();

export type ArchivedOperation = z.infer<typeof archiveEntry> & { storageKey: string };

function archiveKey(userId: string, suffix: string): string {
  return `${archivePrefix}${encodeURIComponent(userId)}:${new Date().toISOString()}:${suffix}`;
}

function writeArchive(storageKey: string, entry: z.infer<typeof archiveEntry>): boolean {
  if (readRaw(storageKey) !== null) return false;
  const ok = setRaw(storageKey, JSON.stringify(entry));
  notify();
  return ok;
}

function archiveRaw(userId: string, raw: string): boolean {
  return writeArchive(archiveKey(userId, `unreadable-${crypto.randomUUID()}`), {
    version: 1,
    archivedAtUtc: new Date().toISOString(),
    reason: "unreadable",
    userId,
    raw,
  });
}

/** Copies a reviewed request into the archive. Its pending record is removed only after this succeeded. */
export function archivePending(record: PendingOperation): boolean {
  return writeArchive(archiveKey(record.userId, encodeURIComponent(record.key)), {
    version: 1,
    archivedAtUtc: new Date().toISOString(),
    reason: "conflict-reviewed",
    userId: record.userId,
    record,
  });
}

function archiveKeysOf(userId: string): string[] {
  const prefix = `${archivePrefix}${encodeURIComponent(userId)}:`;
  const keys: string[] = [];
  try {
    for (let index = 0; index < window.localStorage.length; index++) {
      const key = window.localStorage.key(index);
      if (key?.startsWith(prefix)) keys.push(key);
    }
  } catch {
    return [];
  }
  return keys.sort();
}

/** The user's archived requests, newest first; for one product when `productId` is given. */
export function readArchive(userId: string, productId?: string): ArchivedOperation[] {
  const entries: ArchivedOperation[] = [];
  for (const storageKey of archiveKeysOf(userId)) {
    const raw = readRaw(storageKey);
    if (raw === null) continue;
    try {
      const parsed = archiveEntry.safeParse(JSON.parse(raw));
      if (!parsed.success || parsed.data.userId !== userId) continue;
      if (productId !== undefined && parsed.data.record?.productId !== productId) continue;
      entries.push({ ...parsed.data, storageKey });
    } catch {
      continue;
    }
  }
  return entries.reverse();
}

// ---- React -------------------------------------------------------------------------------------------------

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  // Another tab of the same user may create, settle or archive a record.
  const onStorage = (event: StorageEvent) => {
    if (event.key === null || event.key.startsWith(rootPrefix)) listener();
  };
  window.addEventListener("storage", onStorage);
  return () => {
    listeners.delete(listener);
    window.removeEventListener("storage", onStorage);
  };
}

export interface PendingView {
  record: PendingOperation;
  storageKey: string;
  /**
   * As stored, except that "sending" means "sent by this page, waiting": a stored "sending" that this page is
   * not waiting for belongs to another tab or to a page that went away (the caller tells the two apart).
   */
  status: PendingStatus;
  /** Whether this page is the one waiting for the answer. */
  sendingHere: boolean;
}

/**
 * The unresolved stock change of a product for the signed-in user, if any (only one can exist: every operation
 * of the product checks all its slots under the same lock), and a fingerprint of the stored state that changes whenever any tab changes it.
 */
export function usePendingOperation(
  userId: string | null,
  scope: ProductScope,
  productId: string,
): { pending: PendingView | null; snapshot: string } {
  // The scope is compared by value: callers may create a new object on every render.
  const scopeId = scopePart(scope);
  const storageKeys = useMemo(
    () =>
      userId === null
        ? []
        : operations.map((operation) => keyOf(userId, scopeId, productId, operation)),
    [userId, scopeId, productId],
  );
  // The snapshot is a string, so React sees a change only when a record or its flight really changed.
  const snapshot = useSyncExternalStore(subscribe, () =>
    storageKeys.map((key) => `${inFlight.has(key) ? 1 : 0}${readRaw(key) ?? ""}`).join("\u0000"),
  );

  const pending = useMemo(() => {
    void snapshot;
    for (const storageKey of storageKeys) {
      const record = readPending(storageKey);
      if (record === null) continue;
      return { record, storageKey, status: record.status, sendingHere: inFlight.has(storageKey) };
    }
    return null;
  }, [snapshot, storageKeys]);
  return { pending, snapshot };
}

/** The archived requests of a product, newest first, kept up to date across tabs. */
export function useArchivedOperations(
  userId: string | null,
  productId: string,
): ArchivedOperation[] {
  const snapshot = useSyncExternalStore(subscribe, () =>
    userId === null
      ? ""
      : archiveKeysOf(userId)
          .map((key) => `${key}=${readRaw(key) ?? ""}`)
          .join("\u0000"),
  );
  return useMemo(() => {
    void snapshot;
    return userId === null ? [] : readArchive(userId, productId);
  }, [snapshot, userId, productId]);
}
