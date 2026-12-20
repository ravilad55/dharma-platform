import axios, { AxiosError, type InternalAxiosRequestConfig } from "axios";

import api, { setAccessToken } from "../../src/api/client";
import { useAuthStore } from "../../src/auth/store";
import type { AuthUser } from "../../src/auth/types";
import { useCheckoutStore } from "../../src/features/orders/checkoutStore";

// Everything from the store down to the HTTP adapter is real. Only the device's storage, its random source and the network are replaced.
const mockStorage = new Map<string, string>();
const mockFault: { read?: boolean; write?: boolean; drop?: boolean; remove?: boolean } = {};
jest.mock("expo-secure-store", () => ({
  isAvailableAsync: async () => true,
  getItemAsync: async (key: string) => {
    if (mockFault.read && key.includes("checkout")) throw new Error(`cannot read ${key}`);
    return mockStorage.get(key) ?? null;
  },
  setItemAsync: async (key: string, value: string) => {
    if (mockFault.write && key.includes("checkout")) throw new Error(`cannot write ${key}`);
    if (!mockFault.drop || !key.includes("checkout")) mockStorage.set(key, value);
  },
  deleteItemAsync: async (key: string) => {
    if (mockFault.remove) throw new Error(`cannot delete ${key}`);
    mockStorage.delete(key);
  },
}));
let mockKeyCount = 0;
jest.mock("expo-crypto", () => ({ randomUUID: () => `key-${++mockKeyCount}` }));

type Answer = { status: number; data?: unknown } | "network" | "timeout";
type Sent = { url?: string; key: unknown; body: unknown; timeout?: number; authorization: unknown; storedBefore: string | undefined };

const order = { id: "order-1", orderNumber: "DRM-1", status: 1, subtotal: 1, deliveryFee: 0, serviceCharge: 0, total: 1, currency: "INR", createdAtUtc: "2026-12-20T10:00:00Z" };
const created: Answer = { status: 201, data: order };
const problem = (status: number, code?: string, extra = {}): Answer => ({ status, data: { title: "Order creation could not be completed", code, ...extra } });

let sent: Sent[] = [];
let answers: (Answer | Promise<Answer>)[] = [];

const recordOf = (customerId: string) => mockStorage.get(`dharma.checkout-attempt.${customerId}`);
const store = () => useCheckoutStore.getState();
const signIn = (id: string | null) =>
  useAuthStore.setState(id ? { status: "authenticated", user: { id, scope: "CUSTOMER", sessionId: "s" } as AuthUser } : { status: "unauthenticated", user: null });

/** Like the app process ending: memory is gone, the device's storage stays. */
const restartApp = () => useCheckoutStore.setState(useCheckoutStore.getInitialState(), true);

async function ready(id = "customer-1") {
  signIn(id);
  await store().restoreFor(id);
}

function deferred() {
  let resolve!: (answer: Answer) => void;
  const promise = new Promise<Answer>((done) => (resolve = done));
  return { promise, resolve };
}

const flush = async () => {
  for (let i = 0; i < 30; i++) await Promise.resolve();
};

beforeEach(async () => {
  mockStorage.clear();
  Object.assign(mockFault, { read: false, write: false, drop: false, remove: false });
  mockKeyCount = 0;
  sent = [];
  answers = [];
  restartApp();
  setAccessToken("token-1");
  api.defaults.adapter = async (config: InternalAxiosRequestConfig) => {
    sent.push({
      url: config.url,
      key: config.headers.get("Idempotency-Key"),
      body: config.data ? JSON.parse(config.data as string) : undefined,
      timeout: config.timeout,
      authorization: config.headers.get("Authorization"),
      storedBefore: recordOf("customer-1"),
    });
    const answer = await (answers.shift() ?? created);
    if (answer === "network") throw new AxiosError("Network Error", "ERR_NETWORK", config);
    if (answer === "timeout") throw new AxiosError("timeout of 60000ms exceeded", "ECONNABORTED", config);
    const response = { status: answer.status, data: answer.data, statusText: "", headers: {}, config };
    if (answer.status >= 400) throw new AxiosError(`Request failed with status code ${answer.status}`, "ERR", config, null, response);
    return response;
  };
  await ready();
});

afterEach(() => jest.restoreAllMocks());

describe("before sending", () => {
  it("stores customer, address, key and state, and only then sends", async () => {
    const result = await store().submit("customer-1", "address-1");

    expect(result).toEqual({ kind: "created", order });
    expect(sent).toHaveLength(1);
    expect(sent[0]).toMatchObject({ key: "key-1", body: { addressId: "address-1" }, timeout: 60_000 });
    expect(JSON.parse(sent[0].storedBefore!)).toEqual({ customerId: "customer-1", addressId: "address-1", idempotencyKey: "key-1", state: "sending" });
    expect(recordOf("customer-1")).toBeUndefined();
    expect(store().attempt).toBeNull();
  });

  it.each(["write", "drop"] as const)("sends nothing when the device cannot keep the attempt (%s)", async (fault) => {
    mockFault[fault] = true;
    const result = await store().submit("customer-1", "address-1");

    expect(sent).toHaveLength(0);
    expect(result).toMatchObject({ kind: "failed", error: { message: "Your order could not be prepared on this device. Please try again." } });
    expect(store()).toMatchObject({ attempt: null, submitting: false });

    mockFault[fault] = false;
    await expect(store().submit("customer-1", "address-1")).resolves.toMatchObject({ kind: "created" });
  });

  it("sends nothing until the stored attempt could be read", async () => {
    restartApp();
    mockFault.read = true;
    await store().restoreFor("customer-1");
    expect(store().restore).toBe("failed");
    await expect(store().submit("customer-1", "address-1")).resolves.toEqual({ kind: "ignored" });
    expect(sent).toHaveLength(0);

    mockFault.read = false;
    await store().restoreFor("customer-1");
    expect(store().restore).toBe("ready");
  });

  it("sends nothing if the customer signs out while the attempt is being stored", async () => {
    const submission = store().submit("customer-1", "address-1");
    signIn(null);
    await expect(submission).resolves.toEqual({ kind: "ignored" });
    expect(sent).toHaveLength(0);
    expect(recordOf("customer-1")).toBeUndefined();
  });
});

describe("while the outcome is open", () => {
  it.each<[string, Answer]>([
    ["a lost connection", "network"],
    ["a timeout", "timeout"],
    ["500", problem(500)],
    ["502 from a proxy", { status: 502, data: "<html>" }],
    ["503 order_outcome_unknown", problem(503, "order_outcome_unknown")],
    ["409 order_busy", problem(409, "order_busy")],
    ["409 cart_concurrent", problem(409, "cart_concurrent")],
    ["429", problem(429, "rate_limited")],
    ["403", problem(403)],
    ["a 404 that is not from the order service", { status: 404, data: "not found" }],
    ["a 200 that is not from the order service", { status: 200, data: "<html>Wi-Fi login</html>" }],
  ])("repeats with the same key and address after %s", async (_, answer) => {
    answers = [answer, answer];
    await expect(store().submit("customer-1", "address-1")).resolves.toMatchObject({ kind: "failed" });
    expect(store()).toMatchObject({ submitting: false, attempt: { idempotencyKey: "key-1", addressId: "address-1", state: "unconfirmed" } });
    expect(JSON.parse(recordOf("customer-1")!)).toMatchObject({ state: "unconfirmed" });

    await store().submit("customer-1", "another-address");
    await expect(store().submit("customer-1", null)).resolves.toMatchObject({ kind: "created" });

    expect(sent.map(({ key, body }) => [key, body])).toEqual(Array(3).fill(["key-1", { addressId: "address-1" }]));
    expect(recordOf("customer-1")).toBeUndefined();
  });

  it("keeps key and address through a restart, also if the app ended while sending", async () => {
    answers = [new Promise<Answer>(() => undefined)];
    void store().submit("customer-1", "address-1");
    await flush();
    expect(sent).toHaveLength(1);

    restartApp();
    await ready();
    expect(store().attempt).toMatchObject({ idempotencyKey: "key-1", addressId: "address-1" });
    expect(sent).toHaveLength(1);

    await expect(store().submit("customer-1", "another-address")).resolves.toMatchObject({ kind: "created" });
    expect(sent[1]).toMatchObject({ key: "key-1", body: { addressId: "address-1" } });
  });

  it("keeps the key when the access token is renewed in between", async () => {
    jest.spyOn(console, "warn").mockImplementation(() => undefined);
    mockStorage.set("dharma.refresh-token", "refresh");
    mockStorage.set("dharma.session-id", "session");
    const refresh = jest.spyOn(axios, "post").mockResolvedValue({ status: 200, data: { accessToken: "token-2", refreshToken: "refresh-2", sessionId: "session" } });
    answers = [problem(401), created];

    await expect(store().submit("customer-1", "address-1")).resolves.toMatchObject({ kind: "created" });

    expect(refresh).toHaveBeenCalledTimes(1);
    expect(sent.map(({ key, authorization }) => [key, authorization])).toEqual([["key-1", "Bearer token-1"], ["key-1", "Bearer token-2"]]);
  });

  it("keeps the attempt when the session ends, for when the customer signs in again", async () => {
    jest.spyOn(console, "warn").mockImplementation(() => undefined);
    answers = [problem(401)];
    await expect(store().submit("customer-1", "address-1")).resolves.toEqual({ kind: "ignored" });
    expect(useAuthStore.getState().user).toBeNull();

    await ready();
    await store().submit("customer-1", "address-2");
    expect(sent[1]).toMatchObject({ key: "key-1", body: { addressId: "address-1" } });
  });
});

describe("after a conclusive answer", () => {
  it.each([
    [400, undefined], [404, "address_not_found"], [409, "cart_empty"], [409, "cart_not_found"], [409, "cart_price_changed"], [409, "product_unavailable"],
    [409, "insufficient_stock"], [409, "inventory_not_configured"], [409, "idempotency_conflict"], [422, "order_validation"],
  ])("%i %s ends the attempt, and the next order gets a new key and the new address", async (status, code) => {
    answers = [problem(status, code)];
    await expect(store().submit("customer-1", "address-1")).resolves.toMatchObject({ kind: "failed" });
    expect(store().attempt).toBeNull();
    expect(recordOf("customer-1")).toBeUndefined();

    await store().submit("customer-1", "address-2");
    expect(sent[1]).toMatchObject({ key: "key-2", body: { addressId: "address-2" } });
  });

  it("keeps the products that were refused until the next submission", async () => {
    const items = [{ productId: "product-1", requestedQuantity: 3, availableQuantity: 1 }];
    answers = [problem(409, "insufficient_stock", { items })];
    await store().submit("customer-1", "address-1");
    expect(store().shortages).toEqual(items);

    await store().submit("customer-1", "address-1");
    expect(store().shortages).toEqual([]);
  });

  it("reports the order even if the record cannot be deleted, and the next order still gets a new key", async () => {
    mockFault.remove = true;
    await expect(store().submit("customer-1", "address-1")).resolves.toMatchObject({ kind: "created" });
    await store().submit("customer-1", "address-1");
    expect(sent.map(({ key }) => key)).toEqual(["key-1", "key-2"]);
  });
});

describe("one submission at a time", () => {
  it("sends one request for several calls in the same moment", async () => {
    const results = await Promise.all([1, 2, 3].map(() => store().submit("customer-1", "address-1")));
    expect(sent).toHaveLength(1);
    expect(results.map((result) => result.kind)).toEqual(["created", "ignored", "ignored"]);
  });

  it("sends one request for several repetitions in the same moment", async () => {
    answers = ["network"];
    await store().submit("customer-1", "address-1");
    await Promise.all([1, 2, 3].map(() => store().submit("customer-1", "address-1")));
    expect(sent).toHaveLength(2);
  });
});

describe("several customers on one device", () => {
  it("never shows or sends the attempt of another customer", async () => {
    answers = ["network"];
    await store().submit("customer-1", "address-1");

    await ready("customer-2");
    expect(store().attempt).toBeNull();
    await expect(store().submit("customer-1", "address-1")).resolves.toEqual({ kind: "ignored" });
    await store().submit("customer-2", "address-of-2");
    expect(sent[1]).toMatchObject({ key: "key-2", body: { addressId: "address-of-2" } });

    await ready("customer-1");
    expect(store().attempt).toMatchObject({ idempotencyKey: "key-1", addressId: "address-1" });
  });

  it("does not give an answer to the next customer, but settles the record it belongs to", async () => {
    const answer = deferred();
    answers = [answer.promise];
    const submission = store().submit("customer-1", "address-1");
    await flush();
    await ready("customer-2");
    answer.resolve(created);

    await expect(submission).resolves.toEqual({ kind: "ignored" });
    expect(store()).toMatchObject({ customerId: "customer-2", attempt: null, submitting: false });
    expect(recordOf("customer-1")).toBeUndefined();
  });

  it("ignores a late answer once a newer attempt exists", async () => {
    const late = deferred();
    answers = [late.promise, problem(409, "cart_empty"), "network"];
    const first = store().submit("customer-1", "address-1");
    await flush();
    await ready("customer-2");
    await ready("customer-1");
    await store().submit("customer-1", "address-1"); // the same key; refused conclusively
    await store().submit("customer-1", "address-1"); // a new key; open
    late.resolve("network");
    await first;

    expect(sent.map(({ key }) => key)).toEqual(["key-1", "key-1", "key-2"]);
    expect(store().attempt).toMatchObject({ idempotencyKey: "key-2" });
    expect(JSON.parse(recordOf("customer-1")!)).toMatchObject({ idempotencyKey: "key-2" });
  });

  it.each(["not json", "null", "{}", JSON.stringify({ customerId: "customer-2", addressId: "a", idempotencyKey: "k", state: "sending" })])(
    "does not use a record that is damaged or of someone else: %s", async (value) => {
      mockStorage.set("dharma.checkout-attempt.customer-1", value);
      restartApp();
      await ready();
      expect(store()).toMatchObject({ restore: "ready", attempt: null });
    });
});

describe("giving up an open order", () => {
  const cancelled: Answer = { status: 200, data: {} };
  const open = async () => {
    answers = ["timeout"];
    await store().submit("customer-1", "address-1");
    sent = [];
  };

  it("repeats the stored request, cancels the order it stands for, and only then forgets the attempt", async () => {
    await open();
    answers = [created, cancelled];
    await expect(store().giveUp("customer-1")).resolves.toEqual({ kind: "created", order });
    expect(sent.map(({ url, key, body }) => [url, key, body])).toEqual([["/orders", "key-1", { addressId: "address-1" }], ["/orders/order-1/cancel", "give-up-key-1", undefined]]);
    expect(sent[1].storedBefore).toContain("key-1");
    expect(store().attempt).toBeNull();
    expect(recordOf("customer-1")).toBeUndefined();
  });

  it.each<[string, Answer[]]>([["while the order is looked up", ["network"]], ["while it is cancelled", [created, "timeout"]], ["because the order is busy", [created, problem(409, "order_busy")]]])(
    "keeps key and address if it fails %s, and repeats the same after a restart", async (_, failure) => {
      await open();
      answers = [...failure];
      await expect(store().giveUp("customer-1")).resolves.toMatchObject({ kind: "failed" });
      expect(store().attempt).toMatchObject({ idempotencyKey: "key-1", addressId: "address-1" });

      restartApp();
      await ready();
      sent = [];
      answers = [created, cancelled];
      await expect(store().giveUp("customer-1")).resolves.toMatchObject({ kind: "created" });
      expect(sent.map(({ key }) => key)).toEqual(["key-1", "give-up-key-1"]);
      expect(recordOf("customer-1")).toBeUndefined();
    });

  it("cancels nothing if the server has settled that there is no order", async () => {
    await open();
    answers = [problem(409, "insufficient_stock", { items: [{ productId: "p", requestedQuantity: 2, availableQuantity: 0 }] })];
    await expect(store().giveUp("customer-1")).resolves.toEqual({ kind: "noOrder" });
    expect(sent).toHaveLength(1);
    expect(store()).toMatchObject({ attempt: null, shortages: [] });
  });

  it("shows the order if the shop was faster", async () => {
    await open();
    answers = [created, problem(409, "order_state_conflict")];
    await expect(store().giveUp("customer-1")).resolves.toEqual({ kind: "created", order });
    expect(store().attempt).toBeNull();
  });

  it("does nothing without an open attempt, or while a request is under way", async () => {
    await expect(store().giveUp("customer-1")).resolves.toEqual({ kind: "ignored" });
    await open();
    const results = await Promise.all([store().giveUp("customer-1"), store().submit("customer-1", null), store().giveUp("customer-1")]);
    expect(results.map((result) => result.kind)).toEqual(["created", "ignored", "ignored"]);
  });
});

it("never writes the key to the log", async () => {
  const logs = (["log", "info", "warn", "error", "debug"] as const).map((level) => jest.spyOn(console, level).mockImplementation(() => undefined));
  answers = ["network", problem(401)];
  await store().submit("customer-1", "address-1");
  await store().submit("customer-1", "address-1");
  mockFault.write = true;
  await ready();
  await store().submit("customer-1", "address-1");
  expect(JSON.stringify(logs.map((log) => log.mock.calls))).not.toContain("key-");
});
