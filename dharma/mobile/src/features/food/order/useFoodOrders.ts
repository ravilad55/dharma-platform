import { useCallback, useEffect, useRef, useState } from "react";
import { AppState } from "react-native";
import { useFocusEffect } from "expo-router";
import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";

import { getErrorCode } from "../../../api/errors";
import { checkFoodPayment, confirmFoodQuote, type FoodFulfilment, type FoodOrder, type FoodOrderSummary, type FoodQuote, getFoodOrder, getFoodOrders, getFoodQuote, startFoodPayment } from "../../../api/foodOrders";
import { foodQuerySettings } from "../useFood";
import { foodCartKey } from "../useFoodCart";
import { paymentHandoffs } from "./paymentHandoff";

export const foodOrderKeys = { all: ["food", "orders"] as const, list: ["food", "orders", "list"] as const, one: (orderId: string) => ["food", "orders", orderId] as const };

const QUOTE_SHORTEST_MS = 30_000;
const QUOTE_LONGEST_MS = 600_000;

/**
 * What the customer would pay now. Asking makes a new quote on the server and ends the one before, so it is asked again only for a reason: another
 * choice, a changed cart, the end of the quote, or a refusal. `paused` while an order is on its way.
 */
export function useFoodQuote(request: { fulfilment: FoodFulfilment; addressId?: string } | null, cartVersion: number | undefined, paused: boolean) {
  const queryClient = useQueryClient();
  const queryKey = ["food", "quote", request, cartVersion];
  const query = useQuery({
    ...foodQuerySettings,
    queryKey,
    queryFn: ({ signal }) => getFoodQuote(request!, signal),
    enabled: request !== null && cartVersion !== undefined && !paused,
    staleTime: Infinity,
    // An earlier quote no longer counts on the server.
    gcTime: 0,
  });
  const { data, dataUpdatedAt, refetch } = query;
  const possible = request !== null;
  const renew = useCallback(() => {
    if (possible) void refetch({ cancelRefetch: false });
  }, [possible, refetch]);

  // Between the two limits, because the clock of the device can be wrong. The server decides anyway.
  useEffect(() => {
    if (!data?.expiresAt || paused) return;
    const left = Date.parse(data.expiresAt) - dataUpdatedAt;
    const timer = setTimeout(renew, Math.min(Math.max(left || 0, QUOTE_SHORTEST_MS), QUOTE_LONGEST_MS));
    return () => clearTimeout(timer);
  }, [data, dataUpdatedAt, paused, renew]);

  const agree = useMutation({
    networkMode: "always",
    mutationFn: (quoteId: string) => confirmFoodQuote(quoteId),
    onSuccess: (quote) => queryClient.setQueryData<FoodQuote>(queryKey, quote),
    onError: (error) => {
      if (getErrorCode(error)) renew();
    },
  });
  return { query, agree, renew };
}

/** The customer's food orders, the newest first. */
export function useFoodOrderList() {
  const query = useInfiniteQuery({
    ...foodQuerySettings,
    queryKey: foodOrderKeys.list,
    queryFn: ({ pageParam, signal }) => getFoodOrders(pageParam, signal),
    initialPageParam: 1,
    getNextPageParam: (last) => (last.items.length > 0 && last.page * last.pageSize < last.totalCount ? last.page + 1 : undefined),
  });
  // An order that was placed meanwhile moves the others, so one can be on two pages.
  const orders = [...new Map((query.data?.pages ?? []).flatMap((page) => page.items).map((order): [string, FoodOrderSummary] => [order.id, order])).values()];
  return { query, orders };
}

/** How often the page of an order that is under way asks again. Nothing tells the app that something has happened. */
export const ORDER_REFRESH_MS = 20_000;

export const useFoodOrder = (orderId: string) =>
  // Older than this is old enough for the next question.
  useQuery({ ...foodQuerySettings, staleTime: ORDER_REFRESH_MS / 2, queryKey: foodOrderKeys.one(orderId), queryFn: ({ signal }) => getFoodOrder(orderId, signal), enabled: orderId !== "" });

/** After an order was placed: its answer is shown at once, and the cart on the device is wrong now. */
export function useOrderPlaced() {
  const queryClient = useQueryClient();
  return useCallback((order: FoodOrder) => {
    queryClient.setQueryData(foodOrderKeys.one(order.id), order);
    void queryClient.invalidateQueries({ queryKey: foodOrderKeys.list });
    void queryClient.resetQueries({ queryKey: foodCartKey });
  }, [queryClient]);
}

export const PAYMENT_CHECK_MS = 5_000;

/** Paying one order. Whatever happens in the provider's component, the server is asked afterwards, and only its answer counts. */
export function useFoodPayment(orderId: string, order: FoodOrder | undefined) {
  const queryClient = useQueryClient();
  const busy = useRef(false);
  const asking = useRef(false);
  const questions = useRef(0);
  const [error, setError] = useState<unknown>(null);
  const [paying, setPaying] = useState(false);

  const check = useCallback(async () => {
    // A slower answer to an earlier question must not replace this one.
    const number = ++questions.current;
    await queryClient.cancelQueries({ queryKey: foodOrderKeys.one(orderId) });
    const answer = await checkFoodPayment(orderId);
    if (number !== questions.current) return;
    queryClient.setQueryData(foodOrderKeys.one(orderId), answer);
    void queryClient.invalidateQueries({ queryKey: foodOrderKeys.list });
  }, [queryClient, orderId]);

  /** One at a time: two quick taps must not open two payments. */
  const run = async (action: () => Promise<void>) => {
    if (busy.current) return;
    busy.current = true;
    setPaying(true);
    setError(null);
    try {
      await action();
    } catch (problem) {
      setError(problem);
      // The refusal is about the order as it is now.
      await queryClient.refetchQueries({ queryKey: foodOrderKeys.one(orderId) });
    } finally {
      busy.current = false;
      setPaying(false);
    }
  };
  const pay = () =>
    run(async () => {
      const start = await startFoodPayment(orderId);
      const open = paymentHandoffs[start.provider];
      if (!open) throw new NoPaymentComponent();
      // Closed, failed or "paid": what the component says is no proof of anything.
      await open(start).catch(() => undefined);
      await check();
    });

  const waiting = order?.status === "pending_payment" && order.paymentStatus === "initiated";
  useFocusEffect(
    useCallback(() => {
      if (!waiting) return;
      const ask = () => {
        if (busy.current || asking.current || AppState.currentState === "background") return;
        asking.current = true;
        // Without an answer the next question follows soon.
        void check().catch(() => undefined).finally(() => { asking.current = false; });
      };
      const timer = setInterval(ask, PAYMENT_CHECK_MS);
      // Back from the app of a bank.
      const subscription = AppState.addEventListener("change", (state) => {
        if (state === "active") ask();
      });
      return () => {
        clearInterval(timer);
        subscription.remove();
      };
    }, [waiting, check])
  );
  return { paying, error, waiting, pay, checkNow: () => run(check) };
}

/** The server uses a provider that this version of the app does not know. */
export class NoPaymentComponent extends Error {}
