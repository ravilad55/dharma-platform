import React from "react";
import { AppState, type AppStateStatus } from "react-native";
import { act, fireEvent, render } from "@testing-library/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import axios, { AxiosError, type InternalAxiosRequestConfig } from "axios";

import Index from "../../app/index";
import ProtectedLayout from "../../app/(protected)/_layout";
import api, { clearAccessToken } from "../../src/api/client";
import { useAuthStore } from "../../src/auth/store";
import { useCheckoutStore } from "../../src/features/orders/checkoutStore";

// Store, client, storage and checkout are real. Only the device's storage and the network are replaced.
const mockStorage = new Map<string, string>();
const mockFault = { write: false, read: false };
jest.mock("expo-secure-store", () => ({
  isAvailableAsync: async () => true,
  getItemAsync: async (key: string) => {
    if (mockFault.read) throw new Error("cannot read");
    return mockStorage.get(key) ?? null;
  },
  setItemAsync: async (key: string, value: string) => {
    if (mockFault.write) throw new Error("cannot write");
    mockStorage.set(key, value);
  },
  deleteItemAsync: async (key: string) => void mockStorage.delete(key),
}));
let mockKeys = 0;
jest.mock("expo-crypto", () => ({ randomUUID: () => `key-${++mockKeys}` }));
jest.mock("expo-router", () => {
  const { Text } = jest.requireActual("react-native");
  function Stack() {
    return <Text>screens</Text>;
  }
  Stack.Screen = function Screen() {
    return null;
  };
  return { Stack, router: { replace: jest.fn() }, Redirect: ({ href }: { href: string }) => <Text>{`redirect ${href}`}</Text> };
});

type Connection = "online" | "offline" | "timeout" | "answerLost" | number | { status: number; data: unknown };

/** The authentication contract of Dharma.Api: refresh tokens work once, a second use ends the session, and every refusal names its code. */
const server = {
  connection: "online" as Connection,
  /** Instead of the connection, for the next refreshes only. */
  refreshFaults: [] as Connection[],
  hold: null as Promise<void> | null,
  session: { id: "s-1", active: true, expired: false },
  usable: "refresh-1",
  access: "",
  count: 1,
  orders: new Map<string, unknown>(),
  requests: [] as { path: string; authorization: unknown; key: unknown; body: Record<string, unknown> | null; timeout?: number; reached: boolean }[],
};
const user = { id: "customer-1", displayName: "Asha", scope: "CUSTOMER" as const, sessionId: "s-1" };
const sentTo = (path: string) => server.requests.filter((request) => request.path === path);

function answer(path: string, body: Record<string, unknown> | null, authorization: unknown, key: unknown): { status: number; data?: unknown } {
  const refuse = (code: string, status = 401) => ({ status, data: { title: "The session is no longer valid.", code } });
  if (path === "/auth/refresh") {
    if (!String(body?.refreshToken).startsWith("refresh-")) return refuse("refresh_invalid");
    if (!server.session.active || server.session.expired) return refuse("session_revoked");
    if (body?.refreshToken !== server.usable) {
      server.session.active = false;
      return refuse("refresh_reuse_detected");
    }
    server.count++;
    server.usable = `refresh-${server.count}`;
    server.access = `access-${server.count}`;
    return { status: 200, data: { user, accessToken: server.access, refreshToken: server.usable, sessionId: "s-1", tokenType: "Bearer" } };
  }
  if (!server.access || authorization !== `Bearer ${server.access}` || !server.session.active) return { status: 401 };
  if (path === "/auth/me") return { status: 200, data: user };
  if (path === "/auth/logout") {
    if (body?.sessionId === server.session.id) server.session.active = false;
    return { status: 204 };
  }
  if (path === "/orders") {
    if (!server.orders.has(String(key))) server.orders.set(String(key), { id: `order-${server.orders.size + 1}`, orderNumber: "DRM-1" });
    return { status: 201, data: server.orders.get(String(key)) };
  }
  return { status: 200, data: { path } };
}

async function network(config: InternalAxiosRequestConfig) {
  const path = `/${(config.url ?? "").replace(/^https?:\/\/[^/]+/, "").replace(/^\/?(api\/v1\/)?/, "")}`;
  const body = typeof config.data === "string" ? JSON.parse(config.data) : null;
  const request = { path, authorization: config.headers.Authorization, key: config.headers["Idempotency-Key"], body, timeout: config.timeout, reached: false };
  server.requests.push(request);
  const connection = (path === "/auth/refresh" ? server.refreshFaults.shift() : undefined) ?? server.connection;
  if (path === "/auth/refresh" && server.hold) await server.hold;
  await Promise.resolve();
  if (connection === "offline") throw new AxiosError("Network Error", "ERR_NETWORK", config);
  if (connection === "timeout") throw new AxiosError("timeout exceeded", "ECONNABORTED", config);
  request.reached = true;
  const result = typeof connection === "number" ? { status: connection, data: "<html>" } : typeof connection === "object" ? connection : answer(path, body, request.authorization, request.key);
  if (connection === "answerLost") throw new AxiosError("Network Error", "ERR_NETWORK", config);
  const response = { data: result.data, status: result.status, statusText: "", headers: {}, config };
  if (result.status >= 400) throw new AxiosError(`Request failed with status code ${result.status}`, "ERR_BAD_REQUEST", config, null, response);
  return response;
}

const auth = () => useAuthStore.getState();
const stored = () => mockStorage.get("dharma.refresh-token");
const errorOf = (promise: Promise<unknown>) => promise.then(() => null, (error: AxiosError) => error);
/** Like the app process ending: memory is gone, the device's storage and the server stay. */
function restartApp() {
  clearAccessToken();
  useAuthStore.setState({ status: "bootstrapping", user: null, challenge: null, phoneNumber: "", onboardingCompleted: false });
  useCheckoutStore.setState(useCheckoutStore.getInitialState(), true);
}
const expireAccessToken = () => (server.access = "");
async function signedIn() {
  await auth().bootstrap();
  expect(auth().status).toBe("authenticated");
  server.requests = [];
}
function expectSessionKept(token = "refresh-1") {
  expect(stored()).toBe(token);
  expect(mockStorage.get("dharma.session-id")).toBe("s-1");
  expect(server.session.active).toBe(true);
}
function expectSignedOut() {
  expect(auth()).toMatchObject({ status: "unauthenticated", user: null });
  expect(stored()).toBeUndefined();
  expect(mockStorage.get("dharma.session-id")).toBeUndefined();
}

let warn: jest.SpyInstance;
beforeEach(() => {
  mockStorage.clear();
  mockStorage.set("dharma.refresh-token", "refresh-1");
  mockStorage.set("dharma.session-id", "s-1");
  mockStorage.set("dharma_onboarding_completed", "true");
  Object.assign(mockFault, { write: false, read: false });
  mockKeys = 0;
  Object.assign(server, { connection: "online", refreshFaults: [], hold: null, session: { id: "s-1", active: true, expired: false }, usable: "refresh-1", access: "", count: 1, orders: new Map(), requests: [] });
  axios.defaults.adapter = network;
  api.defaults.adapter = network;
  warn = jest.spyOn(console, "warn").mockImplementation(() => undefined);
  restartApp();
});
afterEach(() => {
  // Neither kind of token may ever be in the log, whatever happened in the test.
  expect(JSON.stringify(warn.mock.calls)).not.toMatch(/refresh-\d|access-\d/);
  jest.restoreAllMocks();
});

describe("Restoring the session at the start of the app", () => {
  it("online with a valid refresh token: signed in, and the new token is stored", async () => {
    await auth().bootstrap();
    expect(auth()).toMatchObject({ status: "authenticated", user });
    expectSessionKept("refresh-2");
    expect(sentTo("/auth/refresh")).toHaveLength(1);
  });

  it.each<[string, Connection]>([
    ["offline", "offline"],
    ["timeout", "timeout"],
    ["server 503", 503],
    ["server 500", 500],
    ["too many requests", { status: 429, data: { code: "rate_limited" } }],
    ["another renewal is running", { status: 409, data: { code: "refresh_concurrent" } }],
    ["401 that does not come from the auth service", 401],
    ["page of a Wi-Fi login", 200],
  ])("%s: the session stays stored and pending, and is restored when the server answers", async (_, connection) => {
    server.connection = connection;
    await auth().bootstrap();
    expect(auth()).toMatchObject({ status: "sessionPending", user: null, onboardingCompleted: true });
    expectSessionKept();

    server.connection = "online";
    await auth().bootstrap();
    expect(auth()).toMatchObject({ status: "authenticated", user });
    expectSessionKept("refresh-2");
  });

  it("does not wait for an answer for ever", async () => {
    await auth().bootstrap();
    expect(sentTo("/auth/refresh")[0].timeout).toBe(30_000);
  });

  it("restarts while offline keep the session every time", async () => {
    server.connection = "offline";
    for (let i = 0; i < 4; i++) {
      restartApp();
      await auth().bootstrap();
      expect(auth().status).toBe("sessionPending");
    }
    expectSessionKept();
    server.connection = "online";
    restartApp();
    await auth().bootstrap();
    expect(auth().status).toBe("authenticated");
  });

  it.each<[string, string, () => void]>([
    ["invalid", "refresh_invalid", () => mockStorage.set("dharma.refresh-token", "unknown")],
    ["revoked", "session_revoked", () => (server.session.active = false)],
    ["expired", "session_revoked", () => (server.session.expired = true)],
    ["already used", "refresh_reuse_detected", () => (server.usable = "refresh-9")],
  ])("a refresh token that the server calls %s ends the session (%s)", async (_, __, arrange) => {
    arrange();
    await auth().bootstrap();
    expectSignedOut();
    expect(auth().onboardingCompleted).toBe(true);
  });

  it("a token that is revoked while the app is offline ends the session after the reconnect, not before", async () => {
    server.connection = "offline";
    await auth().bootstrap();
    server.session.active = false;
    expect(stored()).toBe("refresh-1");
    server.connection = "online";
    await auth().bootstrap();
    expectSignedOut();
  });

  it("a failed request for the profile does not end the renewed session", async () => {
    server.refreshFaults = ["online"];
    server.connection = "offline";
    await auth().bootstrap();
    expect(auth()).toMatchObject({ status: "authenticated", user });
    expectSessionKept("refresh-2");
  });

  it("device storage that cannot be read for a moment does not end the session", async () => {
    mockFault.read = true;
    await auth().bootstrap();
    expect(auth().status).toBe("sessionPending");
    mockFault.read = false;
    await auth().bootstrap();
    expect(auth().status).toBe("authenticated");
  });

  it("a renewed session keeps working if the new token cannot be stored", async () => {
    mockFault.write = true;
    await auth().bootstrap();
    expect(auth().status).toBe("authenticated");
    expect((await api.get("/cart")).status).toBe(200);
  });
});

describe("Renewal while the app is in use", () => {
  it.each<[string, Connection]>([["offline", "offline"], ["timeout", "timeout"], ["503", 503], ["409", { status: 409, data: { code: "refresh_concurrent" } }]])(
    "%s: the customer stays signed in, the request fails like any other without connection, and the next one works",
    async (_, fault) => {
      await signedIn();
      expireAccessToken();
      server.refreshFaults = [fault];
      const error = await errorOf(api.get("/cart"));
      expect(error).toMatchObject({ code: "ERR_NETWORK", message: "Network Error" });
      expect(error?.response).toBeUndefined();
      expect(auth()).toMatchObject({ status: "authenticated", user });
      expectSessionKept("refresh-2");

      expect((await api.get("/cart")).data).toEqual({ path: "/cart" });
      expectSessionKept("refresh-3");
    },
  );

  it("many interruptions in a row: no request repeats itself, and the session survives", async () => {
    await signedIn();
    expireAccessToken();
    const faults: Connection[] = ["offline", "timeout", 503, "offline", 502, "timeout"];
    server.refreshFaults = [...faults];
    for (let i = 0; i < faults.length; i++) expect(await errorOf(api.get("/cart"))).not.toBeNull();
    expect(sentTo("/auth/refresh")).toHaveLength(faults.length);
    expect(sentTo("/cart")).toHaveLength(faults.length);
    expectSessionKept("refresh-2");
    expect((await api.get("/cart")).status).toBe(200);
    expect(auth().status).toBe("authenticated");
  });

  it("simultaneous requests share one renewal, also when it fails", async () => {
    await signedIn();
    expireAccessToken();
    server.refreshFaults = ["offline"];
    const failed = await Promise.all(["/cart", "/orders/1", "/addresses"].map((path) => errorOf(api.get(path))));
    expect(failed.every((error) => error?.code === "ERR_NETWORK")).toBe(true);
    expect(sentTo("/auth/refresh")).toHaveLength(1);

    const ok = await Promise.all(["/cart", "/orders/1", "/addresses"].map((path) => api.get(path)));
    expect(ok.map((response) => response.status)).toEqual([200, 200, 200]);
    expect(sentTo("/auth/refresh")).toHaveLength(2);
    expectSessionKept("refresh-3");
  });

  it("the start page, a screen and a request at the same time share one renewal", async () => {
    await Promise.all([auth().bootstrap(), auth().bootstrap(), api.get("/cart")]);
    expect(sentTo("/auth/refresh")).toHaveLength(1);
    expect(auth().status).toBe("authenticated");
    expectSessionKept("refresh-2");
  });

  it("a 401 for the previous token that arrives after the renewal does not start another one", async () => {
    await signedIn();
    const old = server.access;
    expireAccessToken();
    await api.get("/cart");
    expect(sentTo("/auth/refresh")).toHaveLength(1);
    let first = true;
    const late = api.get("/addresses", {
      transformRequest: [(data, headers) => {
        if (first) headers.set("Authorization", `Bearer ${old}`);
        first = false;
        return data;
      }],
    });
    expect((await late).status).toBe(200);
    expect(sentTo("/auth/refresh")).toHaveLength(1);
  });

  it("a revoked session still signs the customer out", async () => {
    await signedIn();
    server.session.active = false;
    expect((await errorOf(api.get("/cart")))?.response?.status).toBe(401);
    expectSignedOut();
  });

  it("the server renewed the token but its answer was lost: the server ends the session at the next try, not the app", async () => {
    await signedIn();
    expireAccessToken();
    server.refreshFaults = ["answerLost"];
    await errorOf(api.get("/cart"));
    expect(auth().status).toBe("authenticated");
    expect(stored()).toBe("refresh-2");
    await errorOf(api.get("/cart"));
    expectSignedOut();
  });
});

describe("Logging out", () => {
  it("online: the server ends the session", async () => {
    await signedIn();
    await auth().logout();
    expectSignedOut();
    expect(server.session.active).toBe(false);
  });

  it("offline: the device forgets the session at once and stays signed out after the reconnect. The server was not told", async () => {
    await signedIn();
    server.connection = "offline";
    await auth().logout();
    expectSignedOut();
    expect(sentTo("/auth/logout")).toHaveLength(1);
    expect(server.session.active).toBe(true);
    server.connection = "online";
    restartApp();
    await auth().bootstrap();
    expectSignedOut();
  });

  it("while the session is pending: forgets it, and ends it on the server if that can be reached by then", async () => {
    server.connection = "offline";
    await auth().bootstrap();
    server.connection = "online";
    await auth().logout();
    expectSignedOut();
    expect(sentTo("/auth/logout").at(-1)?.body).toEqual({ sessionId: "s-1", allSessions: false });
    expect(server.session.active).toBe(false);
  });

  it("a renewal that is still running cannot bring the session back", async () => {
    await signedIn();
    expireAccessToken();
    let release!: () => void;
    server.hold = new Promise((done) => (release = done));
    const request = errorOf(api.get("/cart"));
    for (let i = 0; i < 20; i++) await Promise.resolve();
    expect(sentTo("/auth/refresh")).toHaveLength(1);
    server.access = "access-2";
    await auth().logout();
    server.session.active = true;
    release();
    expect(await request).not.toBeNull();
    expectSignedOut();
  });

  it("a refusal of the previous session does not end the new one", async () => {
    await signedIn();
    expireAccessToken();
    let release!: () => void;
    server.hold = new Promise((done) => (release = done));
    server.refreshFaults = [{ status: 401, data: { code: "session_revoked" } }];
    const request = errorOf(api.get("/cart"));
    for (let i = 0; i < 20; i++) await Promise.resolve();
    useAuthStore.setState({ challenge: { challengeId: "c", maskedPhone: "", expiresAtUtc: "", resendAvailableAtUtc: "" }, phoneNumber: "+910000000000" });
    server.connection = { status: 200, data: { user, accessToken: "access-new", refreshToken: "refresh-new", sessionId: "s-2" } };
    await auth().verifyOtp("123456");
    release();
    await request;
    expect(auth().status).toBe("authenticated");
    expect(stored()).toBe("refresh-new");
  });
});

describe("An order whose outcome is open", () => {
  const checkout = () => useCheckoutStore.getState();
  const record = () => mockStorage.get("dharma.checkout-attempt.customer-1");
  async function loseAnswer() {
    await signedIn();
    await checkout().restoreFor(user.id);
    server.connection = "answerLost";
    expect(await checkout().submit(user.id, "address-1")).toMatchObject({ kind: "failed" });
    expect(server.orders.size).toBe(1);
    expect(checkout().attempt?.state).toBe("unconfirmed");
  }

  it("stays open while offline, also after a restart, and is finished with the same key after the reconnect", async () => {
    await loseAnswer();
    server.connection = "offline";
    restartApp();
    await auth().bootstrap();
    expect(auth().status).toBe("sessionPending");
    expect(record()).toBeDefined();

    server.connection = "online";
    await auth().bootstrap();
    await checkout().restoreFor(auth().user!.id);
    expect(checkout().attempt?.idempotencyKey).toBe("key-1");
    expect(await checkout().submit(user.id, null)).toMatchObject({ kind: "created", order: { id: "order-1" } });
    expect(server.orders.size).toBe(1);
    expect(record()).toBeUndefined();
  });

  it.each<[string, Connection]>([
    ["offline", "offline"],
    // Their codes and status would be a final answer if they came from the order service.
    ["409 refresh_concurrent", { status: 409, data: { code: "refresh_concurrent" } }],
    ["400", 400],
  ])("the renewal fails during the repetition (%s): the attempt stays open", async (_, fault) => {
    await loseAnswer();
    server.connection = "online";
    expireAccessToken();
    server.refreshFaults = [fault];
    expect(await checkout().submit(user.id, null)).toMatchObject({ kind: "failed" });
    expect(checkout().attempt?.idempotencyKey).toBe("key-1");
    expect(record()).toContain("key-1");
    expect(auth().status).toBe("authenticated");

    expect(await checkout().submit(user.id, null)).toMatchObject({ kind: "created", order: { id: "order-1" } });
    expect(server.orders.size).toBe(1);
    expect(new Set(sentTo("/orders").map((request) => request.key))).toEqual(new Set(["key-1"]));
  });
});

describe("What the customer sees", () => {
  beforeEach(() => jest.useFakeTimers());
  afterEach(() => jest.useRealTimers());
  const pass = (ms: number) => act(async () => void (await jest.advanceTimersByTimeAsync(ms)));
  function appState() {
    let listener: (state: AppStateStatus) => void = () => undefined;
    jest.spyOn(AppState, "addEventListener").mockImplementation((_, handler) => {
      listener = handler as typeof listener;
      return { remove: () => (listener = () => undefined) } as ReturnType<typeof AppState.addEventListener>;
    });
    return (state: AppStateStatus) => act(async () => { listener(state); await jest.advanceTimersByTimeAsync(0); });
  }

  it("offline start: no login page, and Home opens by itself soon after the connection is back", async () => {
    server.connection = "offline";
    const screen = await render(<Index />);
    await pass(0);
    expect(screen.getByTestId("session-pending")).toBeTruthy();
    expect(screen.queryByText(/redirect/)).toBeNull();
    server.connection = "online";
    await pass(3_000);
    expect(screen.getByText("redirect /(protected)/home")).toBeTruthy();
  });

  it("a directly opened screen waits in the same way", async () => {
    server.connection = "offline";
    const screen = await render(<QueryClientProvider client={new QueryClient()}><ProtectedLayout /></QueryClientProvider>);
    await pass(0);
    expect(screen.getByTestId("session-pending")).toBeTruthy();
    server.connection = "online";
    await fireEvent.press(screen.getByTestId("session-retry"));
    await pass(0);
    expect(screen.getByText("screens")).toBeTruthy();
  });

  it("a session that is refused after the reconnect leads to the login", async () => {
    server.connection = "offline";
    const screen = await render(<Index />);
    await pass(0);
    server.session.active = false;
    server.connection = "online";
    await pass(3_000);
    expect(screen.getByText("redirect /(public)/login")).toBeTruthy();
  });

  it("stops trying by itself after about ten minutes. Try Again still works", async () => {
    server.connection = "offline";
    const screen = await render(<Index />);
    // In steps, because each attempt starts the next timer only after it was rendered.
    for (let i = 0; i < 15 * 12; i++) await pass(5_000);
    const total = sentTo("/auth/refresh").length;
    expect(total).toBe(25);
    for (let i = 0; i < 60; i++) await pass(60_000);
    expect(sentTo("/auth/refresh")).toHaveLength(total);
    expectSessionKept();

    server.connection = "online";
    await fireEvent.press(screen.getByTestId("session-retry"));
    await pass(0);
    expect(screen.getByText("redirect /(protected)/home")).toBeTruthy();
  });

  it("does not try in the background, and tries at once when the customer comes back", async () => {
    const change = appState();
    server.connection = "offline";
    const screen = await render(<Index />);
    await pass(0);
    await change("background");
    const before = sentTo("/auth/refresh").length;
    await pass(60 * 60_000);
    expect(sentTo("/auth/refresh")).toHaveLength(before);
    server.connection = "online";
    await change("active");
    expect(screen.getByText("redirect /(protected)/home")).toBeTruthy();
    expect(sentTo("/auth/refresh")).toHaveLength(before + 1);
  });

  it("offers to log out, so that a session that never comes back does not block the app", async () => {
    server.connection = "offline";
    const screen = await render(<Index />);
    await pass(0);
    await fireEvent.press(screen.getByTestId("logout"));
    expect(stored()).toBe("refresh-1");
    await fireEvent.press(screen.getByTestId("logout-confirm"));
    await pass(0);
    expect(screen.getByText("redirect /(public)/login")).toBeTruthy();
    expectSignedOut();
  });
});
