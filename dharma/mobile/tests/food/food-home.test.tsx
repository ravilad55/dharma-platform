import React from "react";
import { act, fireEvent, waitFor, within } from "@testing-library/react-native";

import FoodHomeScreen from "../../app/(protected)/food/index";
import type { FoodOutlet } from "../../src/api/food";
import { FOOD_REFRESH_MS } from "../../src/features/food/useFood";
import { useFoodPinStore } from "../../src/features/food/pinStore";
import { address, endSession, everyWord, FakeServer, KITCHEN, outletCard, RESTAURANT, type Seen, show, startSession } from "./foodKit";
import { mockDevice, mockRouter } from "./mocks";

jest.mock("expo-router", () => jest.requireActual("./mocks").routerModule);
jest.mock("expo-secure-store", () => jest.requireActual("./mocks").secureStoreModule);
jest.mock("react-native-safe-area-context", () => jest.requireActual("./mocks").safeAreaModule);
jest.mock("../../src/features/samagri/productImages", () => ({ getLocalProductImage: () => undefined }));

const LIST = "/food/outlets";
const page = (items: FoodOutlet[], totalCount = items.length, number = 1) => ({ data: { items, page: number, pageSize: 20, totalCount } });
const kitchen = outletCard({ id: KITCHEN, name: "Zesty Kitchen", kind: "cloud_kitchen", services: { dineIn: false, takeaway: true, delivery: true } });
let server: FakeServer;
const queries = () => server.to(LIST).map(({ query }) => query);
const type = async (screen: Awaited<ReturnType<typeof show>>, text: string) => fireEvent.changeText(screen.getByPlaceholderText("Search restaurants and kitchens"), text);

beforeEach(() => {
  jest.clearAllMocks();
  mockDevice.clear();
  server = new FakeServer();
  // On purpose not by name: the server decides the order.
  server.routes[LIST] = () => page([kitchen, outletCard()]);
  startSession();
});
afterEach(() => {
  jest.useRealTimers();
  endSession();
});

describe("Food home: the list", () => {
  it("shows restaurants and cloud kitchens in the order of the server, without any filter", async () => {
    const send = server.hold(LIST);
    const screen = await show(<FoodHomeScreen />);
    expect(screen.getByTestId("outlets-loading")).toBeTruthy();
    await send();
    await screen.findByText("Zesty Kitchen");
    expect(screen.getAllByTestId(/^outlet-[0-9]/).map((card) => card.props.testID)).toEqual([`outlet-${KITCHEN}`, `outlet-${RESTAURANT}`]);
    expect(screen.getByText("Cloud kitchen · Pune, Maharashtra")).toBeTruthy();
    expect(screen.getByText("2 places")).toBeTruthy();
    expect(queries()).toEqual(["pageSize=20&page=1"]);
    await fireEvent.press(screen.getByTestId(`outlet-${KITCHEN}`));
    expect(mockRouter.push).toHaveBeenCalledWith({ pathname: "/(protected)/food/[outletId]", params: { outletId: KITCHEN } });
  });

  it("reads a card as one sentence and shows nothing private, even if the server sent it", async () => {
    server.routes[LIST] = () => page([{ ...kitchen, address: { line1: "7 Secret Lane", postalCode: "411099" }, phone: "+912012345678", latitude: 18.5, email: "a@b.in", internalNote: "late papers" } as FoodOutlet]);
    const screen = await show(<FoodHomeScreen />);
    expect(await screen.findByLabelText("Zesty Kitchen, Cloud kitchen, Pune, Maharashtra, Open now, Add your PIN code to check delivery, Takeaway available, view menu")).toBeTruthy();
    expect(everyWord(screen)).not.toMatch(/Secret|411099|2012345678|18\.5|a@b|late papers|rating|₹|min\b/i);
  });

  it("labels closed, paused and dine-in only outlets and keeps them", async () => {
    const closed = { isOpen: false, closesAt: null, opensAt: null };
    server.routes[LIST] = () => page([
      outletCard({ id: "1", name: "Shut", opening: closed, takeaway: "closed", delivery: "closed" }), outletCard({ id: "2", name: "Paused", takeaway: "not_taking_orders", delivery: "not_taking_orders" }),
      outletCard({ id: "3", name: "Tables", takeaway: "not_offered", delivery: "not_offered" }), outletCard({ id: "4", name: "Empty", takeaway: "sold_out", delivery: "sold_out" }),
    ]);
    const screen = await show(<FoodHomeScreen />);
    for (const text of ["Currently closed", "Temporarily unavailable", "Dine-in only", "All dishes currently sold out"]) expect(await screen.findByText(text)).toBeTruthy();
  });

  it("loads further pages at the end, once, and never shows an outlet twice", async () => {
    const outlets = Array.from({ length: 21 }, (_, index) => outletCard({ id: `id-${index}`, name: `Place ${index}` }));
    server.routes[LIST] = ({ query }) => (query.endsWith("page=2") ? page([outlets[19], outlets[20]], 21, 2) : page(outlets.slice(0, 20), 21));
    const screen = await show(<FoodHomeScreen />);
    await screen.findByText("21 places");
    const list = screen.getByTestId("outlet-list");
    await act(async () => { list.props.onEndReached(); list.props.onEndReached(); });
    await waitFor(() => expect(screen.getByTestId("outlet-list").props.data).toHaveLength(21));
    await act(async () => { screen.getByTestId("outlet-list").props.onEndReached(); });
    expect(queries()).toEqual(["pageSize=20&page=1", "pageSize=20&page=2"]);
  });

  it("offers to try again if a further page fails, and keeps the list", async () => {
    server.routes[LIST] = ({ query }) => (query.endsWith("page=2") ? { status: 400 } : page([kitchen], 40));
    const screen = await show(<FoodHomeScreen />);
    await screen.findByText("Zesty Kitchen");
    await act(async () => { screen.getByTestId("outlet-list").props.onEndReached(); });
    await fireEvent.press(await screen.findByTestId("more-again"));
    expect(screen.getByText("Zesty Kitchen")).toBeTruthy();
    expect(screen.queryByTestId("food-stale")).toBeNull();
    await waitFor(() => expect(queries().filter((query) => query.endsWith("page=2"))).toHaveLength(2));
  });
});

describe("Food home: PIN code", () => {
  it("asks for the PIN code of the selected address from the first request on", async () => {
    server.routes["/addresses"] = () => ({ data: [address("411038")] });
    server.routes[LIST] = ({ query }) => page([outletCard({ delivery: query.includes("pin=411038") ? "available" : "pin_required" })]);
    const screen = await show(<FoodHomeScreen />);
    expect(await within(await screen.findByTestId(`outlet-${RESTAURANT}`)).findByText("Delivers to 411038")).toBeTruthy();
    expect(screen.getByText("411038 · Home")).toBeTruthy();
    expect(queries()).toEqual(["pageSize=20&pin=411038&page=1"]);
  });

  it("promises nothing without one, and asks for it only if the customer wants delivery", async () => {
    const screen = await show(<FoodHomeScreen />);
    await screen.findByText("Zesty Kitchen");
    expect(screen.queryByText(/^Delivers to/)).toBeNull();
    expect(screen.getAllByText("Add your PIN code to check delivery")).toHaveLength(2);
    expect(screen.queryByTestId("pin-prompt")).toBeNull();
    expect(screen.queryByTestId("quick-delivers")).toBeNull();
    await fireEvent.press(screen.getByTestId("open-filters"));
    await fireEvent.press(screen.getByTestId("filter-service-delivery"));
    expect(screen.getByTestId("pin-prompt")).toBeTruthy();
  });

  it("loads the list again after a change and says what is not served", async () => {
    server.routes[LIST] = ({ query }) => page([outletCard({ delivery: query.includes("pin=560001") ? "pin_not_served" : "pin_required" })]);
    const screen = await show(<FoodHomeScreen />);
    await screen.findByText("Example Restaurant");
    await fireEvent.press(screen.getByLabelText(/Tap to change location/));
    await fireEvent.changeText(screen.getByTestId("pin-input"), "560001");
    await fireEvent.press(screen.getByTestId("pin-save"));
    expect(await screen.findByText("Does not deliver to 560001")).toBeTruthy();
    expect(screen.queryByTestId("pin-sheet")).toBeNull();
    // Never part of a route.
    expect(JSON.stringify([mockRouter.push.mock.calls, mockRouter.navigate.mock.calls])).not.toContain("560001");
  });

  it("filters by the PIN code on the server and explains an empty result", async () => {
    useFoodPinStore.setState({ typedPin: "560001" });
    server.routes[LIST] = ({ query }) => page(query.includes("deliversToPin=true") ? [] : [kitchen]);
    const screen = await show(<FoodHomeScreen />);
    await screen.findByText("Zesty Kitchen");
    await fireEvent.press(screen.getByTestId("quick-delivers"));
    expect(await screen.findByText("No delivery to 560001 yet")).toBeTruthy();
    expect(queries().at(-1)).toBe("pageSize=20&pin=560001&deliversToPin=true&page=1");
    await fireEvent.press(screen.getByText("Show All"));
    expect(await screen.findByText("Zesty Kitchen")).toBeTruthy();
    // The PIN code is gone: a filter for it would be refused by the server.
    await fireEvent.press(screen.getByTestId("quick-delivers"));
    await act(async () => useFoodPinStore.setState({ typedPin: null }));
    await screen.findByText("Zesty Kitchen");
    expect(queries().at(-1)).not.toContain("deliversToPin");
  });
});

describe("Food home: search and filters", () => {
  it("sends every filter in the words of the API, with a repeated service", async () => {
    const screen = await show(<FoodHomeScreen />);
    await screen.findByText("Zesty Kitchen");
    await fireEvent.press(screen.getByTestId("open-filters"));
    for (const id of ["filter-kind-cloud_kitchen", "filter-service-takeaway", "filter-service-delivery", "filter-open-now"]) await fireEvent.press(screen.getByTestId(id));
    await waitFor(() => expect(queries().at(-1)).toBe("pageSize=20&kind=cloud_kitchen&service=delivery&service=takeaway&openNow=true&page=1"));
    expect(await screen.findByText("Show 2 Results")).toBeTruthy();
    await fireEvent.press(screen.getByTestId("filters-show"));
    expect(screen.getByLabelText("Filters, 4 active")).toBeTruthy();
    await fireEvent.press(screen.getByTestId("open-filters"));
    await fireEvent.press(screen.getByTestId("filter-kind-restaurant"));
    await fireEvent.press(screen.getByTestId("filter-service-dine_in"));
    await waitFor(() => expect(queries().at(-1)).toContain("kind=restaurant&service=delivery&service=dine_in&service=takeaway"));
    await fireEvent.press(screen.getByTestId("filters-clear"));
    expect(screen.getByTestId("open-filters").props.accessibilityLabel).toBe("Filters");
  });

  it("sends one request for fast typing, and none for a single character", async () => {
    const screen = await show(<FoodHomeScreen />);
    await screen.findByText("Zesty Kitchen");
    await type(screen, "z");
    expect(screen.getByText("Type at least 2 characters.")).toBeTruthy();
    await act(async () => { await new Promise((resolve) => setTimeout(resolve, 500)); });
    expect(queries()).toHaveLength(1);
    for (const text of ["ze", "zes", "zest", "zesty & co"]) await type(screen, text);
    await waitFor(() => expect(queries()).toHaveLength(2));
    expect(new URLSearchParams(queries()[1]).get("search")).toBe("zesty & co");
    await act(async () => { await new Promise((resolve) => setTimeout(resolve, 500)); });
    expect(queries()).toHaveLength(2);
  });

  it("cancels an old search and never shows its late answer", async () => {
    let answerOld!: () => void;
    const late = new Promise<void>((resolve) => { answerOld = resolve; });
    server.routes[LIST] = ({ query }) => (query.includes("search=old") ? { ...page([outletCard({ id: "old", name: "Old Answer" })]), wait: late } : query.includes("search=new") ? page([outletCard({ id: "new", name: "New Answer" })]) : page([kitchen]));
    const screen = await show(<FoodHomeScreen />);
    await screen.findByText("Zesty Kitchen");
    await type(screen, "old");
    await waitFor(() => expect(queries().at(-1)).toContain("search=old"));
    const old: Seen = server.last(LIST)!;
    await type(screen, "new");
    expect(await screen.findByText("New Answer")).toBeTruthy();
    expect(old.signal?.aborted).toBe(true);
    await act(async () => { answerOld(); await late; });
    expect(screen.queryByText("Old Answer")).toBeNull();
    expect(screen.getByText("New Answer")).toBeTruthy();
  });

  it("explains an empty search, empty filters and an empty shop", async () => {
    server.routes[LIST] = () => page([]);
    const screen = await show(<FoodHomeScreen />);
    expect(await screen.findByText("Restaurants and kitchens will appear here soon.")).toBeTruthy();
    await fireEvent.press(screen.getByTestId("quick-open-now"));
    expect(await screen.findByText("Nothing matches these filters.")).toBeTruthy();
    await fireEvent.press(screen.getAllByText("Clear Filters")[0]);
    await type(screen, "xyz");
    expect(await screen.findByText("No restaurant or kitchen matches your search.")).toBeTruthy();
    await fireEvent.press(screen.getByText("Clear Search"));
    expect(await screen.findByText("Restaurants and kitchens will appear here soon.")).toBeTruthy();
  });
});

describe("Food home: failures and freshness", () => {
  it("says that there is no connection, after one more attempt, and recovers", async () => {
    server.routes[LIST] = () => "offline";
    const screen = await show(<FoodHomeScreen />);
    expect(await screen.findByText("Please check your connection.", {}, { timeout: 3000 })).toBeTruthy();
    expect(queries()).toHaveLength(2);
    server.routes[LIST] = () => page([kitchen]);
    await fireEvent.press(screen.getByText("Try Again"));
    expect(await screen.findByText("Zesty Kitchen")).toBeTruthy();
  });

  it("does not repeat a refused request by itself", async () => {
    server.routes[LIST] = () => ({ status: 429, data: { code: "too_many_requests" } });
    const screen = await show(<FoodHomeScreen />);
    expect(await screen.findByText("Too many requests. Please try again shortly.")).toBeTruthy();
    expect(queries()).toHaveLength(1);
  });

  it("asks again when the data are old, and keeps them with a note if that fails", async () => {
    jest.useFakeTimers();
    const screen = await show(<FoodHomeScreen />);
    // First the addresses, then the list for their PIN code.
    for (let step = 0; step < 2; step++) await act(async () => { await jest.advanceTimersByTimeAsync(100); });
    expect(screen.getByText("Zesty Kitchen")).toBeTruthy();
    expect(queries()).toHaveLength(1);
    server.routes[LIST] = () => "offline";
    await act(async () => { await jest.advanceTimersByTimeAsync(FOOD_REFRESH_MS + 2000); });
    expect(queries()).toHaveLength(3);
    expect(screen.getByText("Not up to date. Please check your connection.")).toBeTruthy();
    expect(screen.getByText("Zesty Kitchen")).toBeTruthy();
    server.routes[LIST] = () => page([outletCard({ name: "Newer Name" })]);
    await act(async () => { await jest.advanceTimersByTimeAsync(FOOD_REFRESH_MS); });
    expect(screen.getByText("Newer Name")).toBeTruthy();
    expect(screen.queryByTestId("food-stale")).toBeNull();
  });

  it("reloads by pulling", async () => {
    const screen = await show(<FoodHomeScreen />);
    await screen.findByText("Zesty Kitchen");
    await act(async () => { await screen.getByTestId("outlet-list").props.refreshControl.props.onRefresh(); });
    await waitFor(() => expect(queries()).toHaveLength(2));
  });
});
