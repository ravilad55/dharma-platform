import { act, renderHook, waitFor } from "@testing-library/react-native";

import { useAuthStore } from "../../src/auth/store";
import { useFoodPlacing, usePlaceFoodOrder } from "../../src/features/food/order/placeOrder";
import { FakeServer, foodOrder, QUOTE, startSession } from "./foodKit";
import { mockDevice, mockDeviceFailure } from "./mocks";

jest.mock("expo-secure-store", () => jest.requireActual("./mocks").secureStoreModule);
jest.mock("expo-crypto", () => jest.requireActual("./mocks").cryptoModule);

const ORDERS = "POST /food/orders";
const RECORD = "dharma.food-order-attempt.u";
const wanted = { quoteId: QUOTE, paymentMethod: "cod" as const };
const sent = () => server.to("/food/orders");
let server: FakeServer;

const opened = async () => {
  const hook = await renderHook(() => usePlaceFoodOrder());
  await waitFor(() => expect(hook.result.current.restore).toBe("ready"));
  return hook;
};
/** The app was ended and started again. The device keeps what it has. */
const restart = () => useFoodPlacing.setState({ customerId: null, restore: "loading", attempt: null, sending: false });
const signIn = (id: string) => act(async () => useAuthStore.setState({ status: "authenticated", user: { id, scope: "CUSTOMER", sessionId: id } }));

beforeEach(() => {
  mockDevice.clear();
  mockDeviceFailure.current = null;
  server = new FakeServer();
  server.routes[ORDERS] = () => ({ status: 201, data: foodOrder() });
  startSession();
});

describe("Placing a food order", () => {
  it("keeps the key on the device before it sends, sends quote and method only, and forgets it after the answer", async () => {
    let kept: string | undefined;
    server.routes[ORDERS] = () => {
      kept = mockDevice.get(RECORD);
      return { status: 201, data: foodOrder() };
    };
    const hook = await opened();
    const result = await act(() => hook.result.current.place(wanted));
    expect(result).toEqual({ kind: "placed", order: foodOrder() });
    expect(sent().map(({ body }) => body)).toEqual([wanted]);
    expect(sent()[0].key).toMatch(/^[0-9a-f-]{36}$/);
    expect(JSON.parse(kept!)).toEqual({ customerId: "u", ...wanted, key: sent()[0].key });
    expect(mockDevice.size).toBe(0);
    expect(hook.result.current).toMatchObject({ open: false, sending: false });
  });

  it("sends once for two quick taps", async () => {
    const send = server.hold(ORDERS);
    const hook = await opened();
    let results: Promise<unknown[]>;
    await act(async () => { results = Promise.all([hook.result.current.place(wanted), hook.result.current.place(wanted)]); });
    await waitFor(() => expect(sent()).toHaveLength(1));
    expect(hook.result.current.sending).toBe(true);
    await send();
    expect((await results!).map((result) => (result as { kind: string }).kind)).toEqual(["placed", "ignored"]);
    expect(sent()).toHaveLength(1);
  });

  it.each([
    ["no connection", "offline" as const],
    ["a server error", { status: 500, data: {} }],
    ["an unknown outcome", { status: 503, data: { code: "food_order_outcome_unknown" } }],
    ["a busy server", { status: 409, data: { code: "food_order_busy" } }],
    ["a busy cart", { status: 409, data: { code: "food_cart_busy" } }],
    ["too many requests", { status: 429, data: { code: "rate_limited" } }],
    ["a refusal that is not from the food service", { status: 403, data: "<html>" }],
    ["the page of a Wi-Fi login", { status: 200, data: "<html>" }],
  ])("after %s repeats exactly the same request, also after a restart and whatever is wanted then", async (_name, answer) => {
    server.routes[ORDERS] = () => answer;
    const hook = await opened();
    expect(await act(() => hook.result.current.place(wanted))).toEqual({ kind: "unclear" });
    expect(hook.result.current).toMatchObject({ open: true, sending: false });
    await act(async () => restart());
    await hook.unmount();

    const again = await opened();
    expect(again.result.current.open).toBe(true);
    server.routes[ORDERS] = () => ({ status: 201, data: foodOrder() });
    expect(await act(() => again.result.current.place({ quoteId: "another", paymentMethod: "online" }))).toMatchObject({ kind: "placed" });
    expect(sent()).toHaveLength(2);
    expect([sent()[1].key, sent()[1].body]).toEqual([sent()[0].key, wanted]);
    expect(mockDevice.size).toBe(0);
  });

  it.each([[409, "food_quote_expired"], [409, "food_quote_changed"], [404, "food_quote_not_found"], [403, "food_orders_disabled"], [403, "account_not_eligible"], [409, "cod_limit_exceeded"], [422, "address_incomplete"], [409, "idempotency_conflict"]])(
    "after the refusal %i %s starts a new order with a new key", async (status, code) => {
      server.routes[ORDERS] = () => ({ status, data: { code } });
      const hook = await opened();
      expect(await act(() => hook.result.current.place(wanted))).toMatchObject({ kind: "refused" });
      expect(hook.result.current.open).toBe(false);
      expect(mockDevice.size).toBe(0);
      server.routes[ORDERS] = () => ({ status: 201, data: foodOrder() });
      await act(() => hook.result.current.place(wanted));
      expect(sent()[1].key).not.toBe(sent()[0].key);
    });

  it("sends nothing if the device cannot keep the key", async () => {
    const hook = await opened();
    mockDeviceFailure.current = "write";
    expect(await act(() => hook.result.current.place(wanted))).toEqual({ kind: "notSent" });
    expect(sent()).toHaveLength(0);
    expect(hook.result.current).toMatchObject({ open: false, sending: false });
  });

  it("does not order while the device cannot say whether an earlier order is open", async () => {
    mockDeviceFailure.current = "read";
    const hook = await renderHook(() => usePlaceFoodOrder());
    await waitFor(() => expect(hook.result.current.restore).toBe("failed"));
    expect(await act(() => hook.result.current.place(wanted))).toEqual({ kind: "ignored" });
    mockDeviceFailure.current = null;
    await act(() => hook.result.current.restoreAgain());
    expect(hook.result.current.restore).toBe("ready");
    expect(sent()).toHaveLength(0);
  });

  it("keeps the customers of one device apart", async () => {
    server.routes[ORDERS] = () => "offline";
    const hook = await opened();
    await act(() => hook.result.current.place(wanted));
    await signIn("u2");
    await waitFor(() => expect(hook.result.current).toMatchObject({ restore: "ready", open: false }));
    server.routes[ORDERS] = () => ({ status: 201, data: foodOrder() });
    await act(() => hook.result.current.place(wanted));
    expect(sent()[1].key).not.toBe(sent()[0].key);
    expect([...mockDevice.keys()]).toEqual([RECORD]);
    await signIn("u");
    await waitFor(() => expect(hook.result.current.open).toBe(true));
  });

  it("shows nothing to the next customer when an answer comes after the change of account", async () => {
    const send = server.hold(ORDERS);
    const hook = await opened();
    let result: Promise<unknown>;
    await act(async () => { result = hook.result.current.place(wanted); });
    await waitFor(() => expect(sent()).toHaveLength(1));
    await signIn("u2");
    await send();
    expect(await result!).toEqual({ kind: "ignored" });
    expect(hook.result.current).toMatchObject({ open: false, sending: false });
  });

  it("ignores a damaged record and one of another customer", async () => {
    for (const text of ["{", "null", JSON.stringify({ customerId: "u2", ...wanted, key: "k" }), JSON.stringify({ customerId: "u", quoteId: QUOTE, paymentMethod: "free", key: "k" })]) {
      mockDevice.set(RECORD, text);
      await act(async () => restart());
      const hook = await opened();
      expect([text, hook.result.current.open]).toEqual([text, false]);
      await hook.unmount();
    }
  });
});
