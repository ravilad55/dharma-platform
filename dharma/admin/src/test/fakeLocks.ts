/**
 * A Web Locks manager for jsdom, which has none. It follows the API's rules that the portal relies on:
 * exclusive and shared modes, `ifAvailable` (granted at once or the callback gets null), `signal` (a waiting
 * request can be aborted), a queue per name, and release when the callback's promise settles.
 * `forceRelease` does what a browser does when the holding tab is closed: the lock is gone although the
 * holder's callback never finished.
 */
type Mode = "exclusive" | "shared";
type Callback = (lock: { name: string; mode: Mode } | null) => unknown;

interface Waiter {
  id: number;
  name: string;
  mode: Mode;
  start: () => void;
}

export class FakeLockManager {
  private held: { id: number; name: string; mode: Mode }[] = [];
  private queue: Waiter[] = [];
  private nextId = 1;

  request(
    name: string,
    optionsOrCallback: { mode?: Mode; ifAvailable?: boolean; signal?: AbortSignal } | Callback,
    maybeCallback?: Callback,
  ): Promise<unknown> {
    const options = typeof optionsOrCallback === "function" ? {} : optionsOrCallback;
    const callback = (typeof optionsOrCallback === "function" ? optionsOrCallback : maybeCallback)!;
    const mode = options.mode ?? "exclusive";

    return new Promise((resolve, reject) => {
      const id = this.nextId++;
      const run = () => {
        this.held.push({ id, name, mode });
        Promise.resolve()
          .then(() => callback({ name, mode }))
          .then(
            (value) => {
              this.release(id);
              resolve(value);
            },
            (error: unknown) => {
              this.release(id);
              reject(error instanceof Error ? error : new Error(String(error)));
            },
          );
      };

      if (this.grantable(name, mode) && !this.queue.some((waiter) => waiter.name === name)) {
        run();
        return;
      }
      if (options.ifAvailable) {
        Promise.resolve()
          .then(() => callback(null))
          .then(resolve, (error: unknown) =>
            reject(error instanceof Error ? error : new Error(String(error))),
          );
        return;
      }
      if (options.signal?.aborted) {
        reject(new DOMException("The request was aborted.", "AbortError"));
        return;
      }
      const waiter: Waiter = { id, name, mode, start: run };
      this.queue.push(waiter);
      options.signal?.addEventListener("abort", () => {
        const index = this.queue.indexOf(waiter);
        if (index < 0) return;
        this.queue.splice(index, 1);
        reject(new DOMException("The request was aborted.", "AbortError"));
        this.pump();
      });
    });
  }

  query(): Promise<{
    held: { name: string; mode: Mode }[];
    pending: { name: string; mode: Mode }[];
  }> {
    return Promise.resolve({
      held: this.held.map(({ name, mode }) => ({ name, mode })),
      pending: this.queue.map(({ name, mode }) => ({ name, mode })),
    });
  }

  /** The holding tab went away: its locks are released although its work never finished. */
  forceRelease(name: string): void {
    this.held = this.held.filter((lock) => lock.name !== name);
    this.pump();
  }

  isHeld(name: string): boolean {
    return this.held.some((lock) => lock.name === name);
  }

  private grantable(name: string, mode: Mode): boolean {
    const holders = this.held.filter((lock) => lock.name === name);
    return mode === "shared"
      ? holders.every((lock) => lock.mode === "shared")
      : holders.length === 0;
  }

  private release(id: number): void {
    this.held = this.held.filter((lock) => lock.id !== id);
    this.pump();
  }

  private pump(): void {
    for (const waiter of [...this.queue]) {
      if (!this.grantable(waiter.name, waiter.mode)) continue;
      // Requests are granted in order: a waiter is not overtaken by later ones of the same name.
      const earlier = this.queue.slice(0, this.queue.indexOf(waiter));
      if (earlier.some((other) => other.name === waiter.name)) continue;
      this.queue.splice(this.queue.indexOf(waiter), 1);
      waiter.start();
    }
  }
}

/** Puts a fresh fake on `navigator.locks` and returns it; `null` removes it (a browser without Web Locks). */
export function installFakeLocks(manager: FakeLockManager | null = new FakeLockManager()) {
  Object.defineProperty(window.navigator, "locks", {
    value: manager ?? undefined,
    configurable: true,
    writable: true,
  });
  if (manager === null) Reflect.deleteProperty(window.navigator, "locks");
  return manager;
}
