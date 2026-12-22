import { useQueryClient } from "@tanstack/react-query";
import { useRef, useState } from "react";

import { orderApi } from "./api";
import { orderDetailOptions, refreshAfterAction } from "./hooks";
import { classifyActionFailure, targetStatus } from "./rules";
import type {
  CancellationInput,
  OrderActionName,
  OrderDetail,
  OrderScope,
  OrderStatusCode,
} from "./types";

/**
 * What the page says about the last action.
 * - `done`: the server confirmed it, in its answer or, after a lost answer, in the order read again.
 * - `not-saved`: the answer was lost, and the order read again is unchanged.
 * - `changed`: the answer was lost, and the order read again is in another status than the action leads to.
 * - `unchecked`: the answer was lost and the order could not be read. Nothing can be sent until it has been.
 * - `refused`: the server refused it; nothing was changed by it.
 */
export type ActionFeedback =
  | { kind: "done"; status: OrderStatusCode; alreadyDone: boolean }
  | { kind: "not-saved"; action: OrderActionName; status: OrderStatusCode }
  | { kind: "changed"; action: OrderActionName; status: OrderStatusCode }
  | { kind: "unchecked"; action: OrderActionName }
  | { kind: "refused"; action: OrderActionName; error: unknown };

/** `ignored`: another action was still running. `invalid`: the server refused fields of the form. */
export type RunResult =
  { kind: "ignored" } | { kind: "finished" } | { kind: "invalid"; error: unknown };

/** A request whose outcome is open. Choosing the same action again repeats exactly this one. */
interface Attempt {
  action: OrderActionName;
  version: string;
  body: string;
  key: string;
}

/**
 * Runs the actions of one order, one at a time. Nothing counts as done before the server says so. When an answer is lost,
 * the order is read again first, and the same action is repeated with the same Idempotency-Key and version, so
 * that the server cannot carry it out twice.
 */
export function useOrderActions(scope: OrderScope, orderId: string) {
  const queryClient = useQueryClient();
  const [pending, setPending] = useState<OrderActionName | "check" | null>(null);
  const [feedback, setFeedback] = useState<ActionFeedback | null>(null);
  /** The order on screen may be out of date, because reading it after an action failed. */
  const [mustReload, setMustReload] = useState(false);
  // Refs, because a second click arrives before React has rendered the disabled button.
  const running = useRef(false);
  const open = useRef<Attempt | null>(null);

  const reload = async (): Promise<OrderDetail | null> => {
    const options = orderDetailOptions(scope, orderId);
    // A reading that started before the action could still show the old status.
    await queryClient.cancelQueries({ queryKey: options.queryKey });
    try {
      const order = await queryClient.fetchQuery(options);
      setMustReload(false);
      return order;
    } catch {
      setMustReload(true);
      return null;
    }
  };

  /** Finds out from the order itself what became of the open attempt. */
  const settle = async (attempt: Attempt) => {
    const order = await reload();
    if (!order) {
      setFeedback({ kind: "unchecked", action: attempt.action });
      return;
    }
    if (order.version === attempt.version) {
      setFeedback({ kind: "not-saved", action: attempt.action, status: order.status });
      return;
    }
    open.current = null;
    setFeedback(
      order.status === targetStatus[attempt.action]
        ? { kind: "done", status: order.status, alreadyDone: false }
        : { kind: "changed", action: attempt.action, status: order.status },
    );
  };

  const exclusively = async (
    what: OrderActionName | "check",
    work: () => Promise<RunResult>,
  ): Promise<RunResult> => {
    if (running.current) return { kind: "ignored" };
    running.current = true;
    setPending(what);
    try {
      return await work();
    } finally {
      running.current = false;
      setPending(null);
    }
  };

  /** Refused fields are returned, for the form; every other outcome ends up in `feedback`. */
  const run = (
    order: Pick<OrderDetail, "id" | "version">,
    action: OrderActionName,
    cancellation?: CancellationInput,
  ): Promise<RunResult> =>
    exclusively(action, async () => {
      if (mustReload) return { kind: "ignored" };
      setFeedback(null);
      const body = JSON.stringify(cancellation ?? null);
      const earlier = open.current;
      const attempt: Attempt =
        earlier?.action === action && earlier.version === order.version && earlier.body === body
          ? earlier
          : { action, version: order.version, body, key: crypto.randomUUID() };
      open.current = attempt;
      try {
        const result = await orderApi.act(scope, order, action, attempt.key, cancellation);
        open.current = null;
        await reload();
        setFeedback({ kind: "done", status: result.status, alreadyDone: !result.changed });
      } catch (error) {
        const failure = classifyActionFailure(error);
        if (failure === "invalid") {
          open.current = null;
          return { kind: "invalid", error };
        }
        if (failure === "uncertain") {
          await settle(attempt);
        } else {
          if (failure === "refused") open.current = null;
          await reload();
          setFeedback({ kind: "refused", action, error });
        }
      }
      refreshAfterAction(queryClient);
      return { kind: "finished" };
    });

  /** Reads the order again, on request, after it could not be read. */
  const check = () =>
    exclusively("check", async () => {
      if (open.current) await settle(open.current);
      else await reload();
      refreshAfterAction(queryClient);
      return { kind: "finished" };
    });

  return {
    run,
    check,
    pending,
    feedback,
    dismissFeedback: () => setFeedback(null),
    mustReload,
  };
}
