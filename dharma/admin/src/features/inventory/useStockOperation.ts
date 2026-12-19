import { type QueryClient, useQueryClient } from "@tanstack/react-query";
import { useCallback, useEffect, useMemo, useRef } from "react";

import { normalizeApiError } from "@/api/errors";
import { useAuth } from "@/features/auth/authContext";
import type { ProductScope } from "@/features/catalog/types";

import { inventoryApi } from "./api";
import { inventoryKeys } from "./hooks";
import {
  archivePending,
  beginFlight,
  createPending,
  endFlight,
  isStorableIfMatch,
  type PendingFailure,
  type PendingOperation,
  type PendingView,
  pendingStorageKey,
  readPending,
  removePending,
  storageKeyOf,
  storageUsable,
  updatePending,
  usePendingOperation,
} from "./pendingOperations";
import { lockManager, productLockName, useLockHeldElsewhere, withProductLock } from "./productLock";
import {
  type InventoryItem,
  type StockChangeResult,
  type StockOperation,
  type StockOperationPayloads,
  stockOperations,
} from "./types";

/**
 * What became of one attempt.
 * - `success`: the server confirmed; the record is gone.
 * - `uncertain`: the change may or may not have been saved; the record stays and only the same request may follow.
 * - `conflict`: the server refused the key because it belongs to another request; the record stays for review.
 * - `rejected`: a definitive answer that nothing was saved; the record is gone, a corrected request gets a new key.
 * - `locked`: another tab holds the product's lock; nothing was checked, created or sent.
 * - `unavailable`: this browser cannot coordinate tabs or keep the request (no Web Locks or no localStorage):
 *   stock changes are refused.
 * - `pending-exists`: an unresolved request of this product exists; nothing new was created.
 * - `stale`: the stock changed since the user reviewed it; nothing was created or sent, no key was made.
 * - `check-failed`: the current stock could not be read before sending; nothing was created or sent.
 * - `storage-failed`: the request could not be stored before sending; nothing was sent.
 * - `changed`: the stored request is no longer the one the user acted on (another tab settled it).
 * - `archived`: a reviewed key conflict was archived and its record removed.
 * - `ignored`: this page is already doing the same; nothing happened.
 */
export type StockOperationOutcome =
  | { kind: "success"; result: StockChangeResult; etag: string; record: PendingOperation }
  | { kind: "uncertain"; error: unknown }
  | { kind: "conflict"; error: unknown }
  | { kind: "rejected"; error: unknown }
  | { kind: "locked" }
  | { kind: "unavailable" }
  | { kind: "pending-exists" }
  | { kind: "stale"; item: InventoryItem; stillApplies: boolean }
  | { kind: "check-failed"; error: unknown }
  | { kind: "storage-failed" }
  | { kind: "changed" }
  | { kind: "archived"; record: PendingOperation }
  | { kind: "ignored" };

/**
 * Whether an answer proves that nothing was saved. Only a 4xx says so, and not every one: `409 inventory_busy`
 * (an earlier request with the key may hold the lock) and the rate limit are repeated with the same key, and
 * `idempotency_conflict` means the key belongs to another request. No answer, a 5xx (500,
 * `503 inventory_outcome_unknown`) or a 408 may follow a saved change whose answer was lost (doc 28 §11, §19.2).
 */
export function classifyFailure(error: unknown): "uncertain" | "conflict" | "rejected" {
  const failure = normalizeApiError(error);
  if (failure.kind !== "http" || failure.status === undefined) return "uncertain";
  if (failure.code === "idempotency_conflict") return "conflict";
  if (failure.code === "inventory_busy" || failure.code === "inventory_outcome_unknown") {
    return "uncertain";
  }
  if (failure.status === 408 || failure.status === 429 || failure.status >= 500) return "uncertain";
  return failure.status >= 400 ? "rejected" : "uncertain";
}

function safeFailure(error: unknown): PendingFailure {
  const { status, code, traceId } = normalizeApiError(error);
  return {
    ...(status !== undefined ? { status } : {}),
    ...(code !== undefined ? { code: code.slice(0, 100) } : {}),
    ...(traceId !== undefined ? { traceId: traceId.slice(0, 200) } : {}),
  };
}

/** Reads the product's stock and ledger again, in every scope it is shown in. */
export function refreshInventory(queryClient: QueryClient, productId: string): Promise<void> {
  return queryClient.invalidateQueries({
    predicate: ({ queryKey }) =>
      queryKey[0] === "inventory" &&
      (queryKey[1] === "detail" || queryKey[1] === "movements") &&
      queryKey[3] === productId,
  });
}

/** The request of a record, to the route of its operation, with its key. */
function sendRecord(record: PendingOperation) {
  const { scope, productId, key } = record;
  switch (record.operation) {
    case "opening-stock":
      return inventoryApi.sendStockChange(scope, productId, "opening-stock", record.payload, key);
    case "receipts":
      return inventoryApi.sendStockChange(scope, productId, "receipts", record.payload, key);
    case "adjustments":
      return inventoryApi.sendStockChange(scope, productId, "adjustments", record.payload, key);
    case "write-offs":
      return inventoryApi.sendStockChange(scope, productId, "write-offs", record.payload, key);
    case "stock-count":
      // The If-Match it was first sent with, never a newer one: the server finds a saved count by its key
      // before it compares the version, so a repetition still gets the first answer (doc 28 §13.2, §19.8).
      return inventoryApi.sendStockChange(
        scope,
        productId,
        "stock-count",
        record.payload,
        key,
        record.ifMatch,
      );
  }
}

/**
 * Sends a stored record exactly as stored: same key, same body, and for a count the same If-Match. The caller holds the product lock. Every
 * storage change afterwards names the record's key, so it can only ever touch this request's record. It runs
 * outside React's lifecycle, so the record is settled even when the drawer is closed before the answer.
 */
export async function sendPending(
  record: PendingOperation,
  queryClient: QueryClient,
): Promise<StockOperationOutcome> {
  const storageKey = storageKeyOf(record);
  if (!beginFlight(storageKey)) return { kind: "ignored" };
  try {
    if (!updatePending({ ...record, status: "sending" })) return { kind: "changed" };
    const { result, etag } = await sendRecord(record);
    removePending(storageKey, record.key);
    void refreshInventory(queryClient, record.productId);
    return { kind: "success", result, etag, record };
  } catch (error) {
    const kind = classifyFailure(error);
    if (kind === "rejected") {
      removePending(storageKey, record.key);
      // The stock may differ from what the form assumed (already configured, not configured, fewer units, or a
      // count made against a version that is no longer current).
      const { status } = normalizeApiError(error);
      if (status === 409 || status === 412 || status === 428) {
        void refreshInventory(queryClient, record.productId);
      }
    } else {
      updatePending({ ...record, status: kind, lastFailure: safeFailure(error) });
    }
    return { kind, error };
  } finally {
    endFlight(storageKey);
  }
}

export type OperationRequest = {
  [T in StockOperation]: { operation: T; payload: StockOperationPayloads[T] };
}[StockOperation];

/** Who acts on which product: everything the lifecycle needs besides the request. */
export interface OperationContext {
  userId: string;
  scope: ProductScope;
  product: { id: string; name: string };
  /** The product's shop, part of the lock's name (from the stock the server reported). */
  shopId: string;
  queryClient: QueryClient;
}

function lockOf(context: OperationContext): string {
  return productLockName(context.userId, context.shopId, context.product.id);
}

/** The slots of every operation of the product: they share its balance, so they share one lock and one check. */
function slotsOf(context: OperationContext): string[] {
  return stockOperations.map((operation) =>
    pendingStorageKey(context.userId, context.scope, context.product.id, operation),
  );
}

function storedWithKey(context: OperationContext, key: string): PendingOperation | undefined {
  for (const slot of slotsOf(context)) {
    const stored = readPending(slot);
    if (stored?.key === key) return stored;
  }
  return undefined;
}

function lockFailure(reason: "held" | "unavailable"): StockOperationOutcome {
  return reason === "held" ? { kind: "locked" } : { kind: "unavailable" };
}

type RecordBase = Omit<PendingOperation, "operation" | "payload">;

/**
 * The record of a new request: a copy of its exact body, under its operation. A count also keeps the If-Match it
 * is sent with.
 */
function recordOf(base: RecordBase, request: OperationRequest, ifMatch: string): PendingOperation {
  switch (request.operation) {
    case "opening-stock":
      return { ...base, operation: "opening-stock", payload: { ...request.payload } };
    case "receipts":
      return { ...base, operation: "receipts", payload: { ...request.payload } };
    case "adjustments":
      return { ...base, operation: "adjustments", payload: { ...request.payload } };
    case "write-offs":
      return { ...base, operation: "write-offs", payload: { ...request.payload } };
    case "stock-count":
      return { ...base, operation: "stock-count", payload: { ...request.payload }, ifMatch };
  }
}

/**
 * A new request, confirmed by the user against the stock version `reviewedVersion`. Under the product lock:
 * nothing unresolved may exist, the stock is read again and must still be at that version, and only then is a
 * key created, stored with the exact body, and sent. Nothing about a stale or locked attempt is kept.
 *
 * A count is sent with the ETag of that same read (the reviewed version), or `"<version>"` where the header
 * cannot be read. The version check here only guards a new key: a stored request is never checked again before
 * a retry, so that a count the server already saved can still be answered from its key.
 */
export async function startStockOperation(
  context: OperationContext,
  request: OperationRequest,
  unit: string,
  reviewedVersion: string | null,
): Promise<StockOperationOutcome> {
  if (!storageUsable()) return { kind: "unavailable" };
  const locked = await withProductLock(
    lockOf(context),
    async (): Promise<StockOperationOutcome> => {
      if (slotsOf(context).some((slot) => readPending(slot) !== null)) {
        return { kind: "pending-exists" };
      }

      let fresh: InventoryItem;
      let etag: string | null;
      try {
        ({ item: fresh, etag } = await context.queryClient.fetchQuery({
          queryKey: inventoryKeys.detail(context.scope, context.product.id),
          queryFn: ({ signal }) => inventoryApi.get(context.scope, context.product.id, signal),
          staleTime: 0,
        }));
      } catch (error) {
        return { kind: "check-failed", error };
      }
      if (fresh.version !== reviewedVersion) {
        const stillApplies =
          request.operation === "opening-stock" ? fresh.version === null : fresh.version !== null;
        return { kind: "stale", item: fresh, stillApplies };
      }
      const ifMatch = etag !== null && isStorableIfMatch(etag) ? etag : `"${fresh.version ?? ""}"`;

      const base = {
        version: 1 as const,
        key: crypto.randomUUID(),
        userId: context.userId,
        scope:
          context.scope.kind === "admin"
            ? { kind: "admin" as const }
            : { kind: "shop" as const, shopId: context.scope.shopId },
        productId: context.product.id,
        productName: context.product.name,
        unit,
        status: "sending" as const,
        createdAtUtc: new Date().toISOString(),
      };
      const record = recordOf(base, request, ifMatch);
      // Stored before it is sent: a reload during the request must not lose the key.
      const created = createPending(record);
      if (created === "occupied") return { kind: "pending-exists" };
      if (created === "storage-failed") return { kind: "storage-failed" };
      return sendPending(record, context.queryClient);
    },
  );
  return locked.acquired ? locked.value : lockFailure(locked.reason);
}

/**
 * Sends the stored request again, unchanged, if it is still the one with `expectedKey` and still unresolved.
 * A request another tab is waiting for cannot be resent: that tab holds the lock.
 */
export async function retryStockOperation(
  context: OperationContext,
  expectedKey: string,
): Promise<StockOperationOutcome> {
  if (!storageUsable()) return { kind: "unavailable" };
  const locked = await withProductLock(
    lockOf(context),
    async (): Promise<StockOperationOutcome> => {
      const record = storedWithKey(context, expectedKey);
      if (record === undefined || record.status === "conflict") return { kind: "changed" };
      return sendPending(record, context.queryClient);
    },
  );
  return locked.acquired ? locked.value : lockFailure(locked.reason);
}

/**
 * After the user reviewed a key conflict: the request (key, body, support reference) goes into the archive,
 * and only once it is safely there is its pending record removed. No new key is created here or after it.
 */
export async function archiveConflict(
  context: OperationContext,
  expectedKey: string,
): Promise<StockOperationOutcome> {
  if (!storageUsable()) return { kind: "unavailable" };
  const locked = await withProductLock(lockOf(context), (): Promise<StockOperationOutcome> => {
    const record = storedWithKey(context, expectedKey);
    if (record === undefined || record.status !== "conflict") {
      return Promise.resolve({ kind: "changed" });
    }
    if (!archivePending(record)) return Promise.resolve({ kind: "storage-failed" });
    removePending(storageKeyOf(record), record.key);
    return Promise.resolve({ kind: "archived", record });
  });
  return locked.acquired ? locked.value : lockFailure(locked.reason);
}

/** How this page sees the product's unresolved request. */
export type PendingDisplay =
  /** This page sent it and waits for the answer. */
  | "sending-here"
  /** Another tab holds the product's lock: it is sending or about to. Nothing can be done here meanwhile. */
  | "elsewhere"
  /** Nobody is waiting for it: the outcome is open and the same request can be sent again. */
  | "uncertain"
  | "conflict";

export interface PendingState {
  view: PendingView;
  display: PendingDisplay;
}

/**
 * The single owner of Idempotency-Keys for the stock forms of one product. `shopId` is the product's shop
 * from the stock detail (null until it is known: then nothing can start).
 */
export function useStockOperation(
  scope: ProductScope,
  product: { id: string; name: string },
  shopId: string | null,
) {
  const { user } = useAuth();
  const queryClient = useQueryClient();
  const userId = user?.id ?? null;
  const { pending: view, snapshot } = usePendingOperation(userId, scope, product.id);
  const lockName =
    userId !== null && shopId !== null ? productLockName(userId, shopId, product.id) : null;
  const heldElsewhere = useLockHeldElsewhere(lockName, snapshot);
  // Fail closed: without Web Locks tabs cannot be coordinated, without localStorage keys cannot be kept.
  const supported = useMemo(() => lockManager() !== null && storageUsable(), []);

  const productName = product.name;
  const context = useMemo<OperationContext | null>(
    () =>
      userId !== null && shopId !== null
        ? { userId, scope, product: { id: product.id, name: productName }, shopId, queryClient }
        : null,
    [userId, scope, product.id, productName, shopId, queryClient],
  );

  // When another tab settles the product's request, the stock is read again here. (A request this page sent
  // refreshes the stock itself when its answer arrives.)
  const last = useRef<{ key: string; sendingHere: boolean } | null>(null);
  const currentKey = view?.record.key ?? null;
  const sendingHere = view?.sendingHere ?? false;
  useEffect(() => {
    const previous = last.current;
    if (previous !== null && previous.key !== currentKey && !previous.sendingHere) {
      void refreshInventory(queryClient, product.id);
    }
    last.current = currentKey === null ? null : { key: currentKey, sendingHere };
  }, [currentKey, sendingHere, queryClient, product.id]);

  const pending: PendingState | null =
    view === null
      ? null
      : {
          view,
          display: view.sendingHere
            ? "sending-here"
            : view.status === "conflict"
              ? "conflict"
              : heldElsewhere
                ? "elsewhere"
                : "uncertain",
        };

  const start = useCallback(
    (request: OperationRequest, unit: string, reviewedVersion: string | null) =>
      context === null
        ? Promise.resolve<StockOperationOutcome>({ kind: "ignored" })
        : startStockOperation(context, request, unit, reviewedVersion),
    [context],
  );

  const pendingKey = view?.record.key ?? null;
  const retry = useCallback(
    () =>
      context === null || pendingKey === null
        ? Promise.resolve<StockOperationOutcome>({ kind: "ignored" })
        : retryStockOperation(context, pendingKey),
    [context, pendingKey],
  );

  const resolveConflict = useCallback(
    () =>
      context === null || pendingKey === null
        ? Promise.resolve<StockOperationOutcome>({ kind: "ignored" })
        : archiveConflict(context, pendingKey),
    [context, pendingKey],
  );

  return {
    pending,
    /** False where Web Locks or localStorage are missing: stock changes are refused (fail closed). */
    supported,
    /** Whether a new request can be started at all (supported and the product's shop known). */
    ready: supported && context !== null,
    start,
    retry,
    resolveConflict,
  };
}

export type StockOperationControl = ReturnType<typeof useStockOperation>;
export type { PendingView };
