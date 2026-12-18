import { useEffect, useState } from "react";

/**
 * One lock per user, shop and product, shared by every tab of the browser through the Web Locks API
 * (`navigator.locks`). Whoever holds it is the only tab that may check for, create, send, resend or archive a
 * stock change of that product, for opening stock and receipts alike. The browser releases it when the holding
 * callback ends or the tab goes away, so a closed or crashed tab never blocks the product for good.
 */
export type ProductLocks = Pick<LockManager, "request" | "query">;

/** The browser's lock manager, or null where there is none (then stock changes are refused: fail closed). */
export function lockManager(): ProductLocks | null {
  if (typeof navigator === "undefined" || !("locks" in navigator)) return null;
  const locks = navigator.locks as ProductLocks | undefined;
  return locks && typeof locks.request === "function" && typeof locks.query === "function"
    ? locks
    : null;
}

export function productLockName(userId: string, shopId: string, productId: string): string {
  return `dharma-admin:inventory-lock:v1:${encodeURIComponent(userId)}:${encodeURIComponent(shopId)}:${encodeURIComponent(productId)}`;
}

export type LockResult<T> =
  { acquired: true; value: T } | { acquired: false; reason: "held" | "unavailable" };

// Locks this page holds itself, so that a second action of the same page is not reported as "another tab".
const heldHere = new Set<string>();

export function isHeldHere(name: string): boolean {
  return heldHere.has(name);
}

/**
 * Runs `work` while holding the product's lock, or not at all: it never waits for another tab. The lock is held
 * until `work` has settled, including the request and every storage update after it.
 */
export async function withProductLock<T>(
  name: string,
  work: () => Promise<T>,
): Promise<LockResult<T>> {
  const locks = lockManager();
  if (locks === null) return { acquired: false, reason: "unavailable" };
  if (heldHere.has(name)) return { acquired: false, reason: "held" };
  let result: LockResult<T> = { acquired: false, reason: "held" };
  await locks.request(name, { ifAvailable: true }, async (lock) => {
    if (lock === null) return;
    heldHere.add(name);
    try {
      result = { acquired: true, value: await work() };
    } finally {
      heldHere.delete(name);
    }
  });
  return result;
}

/**
 * Whether another tab holds the product's lock right now. Re-checked whenever `trigger` changes (the stored
 * records changed); while it is held, a shared request waits for the release, which also covers a tab that
 * was closed without writing anything.
 */
export function useLockHeldElsewhere(name: string | null, trigger: string): boolean {
  // Remembered with the lock it is about, so a change of product never shows the previous one's state.
  const [state, setState] = useState<{ name: string; held: boolean } | null>(null);

  useEffect(() => {
    const locks = lockManager();
    if (name === null || locks === null) return;
    const controller = new AbortController();
    let active = true;
    const watch = async () => {
      const snapshot = await locks.query();
      const held = (snapshot.held ?? []).some((lock) => lock.name === name) && !heldHere.has(name);
      if (!active) return;
      setState({ name, held });
      if (!held) return;
      try {
        // Granted as soon as the holder lets go; released again at once.
        await locks.request(name, { mode: "shared", signal: controller.signal }, () => undefined);
      } catch {
        return; // Aborted: the component is gone or the trigger changed.
      }
      if (active) setState({ name, held: false });
    };
    void watch();
    return () => {
      active = false;
      controller.abort();
    };
  }, [name, trigger]);

  return state !== null && state.name === name && state.held;
}
