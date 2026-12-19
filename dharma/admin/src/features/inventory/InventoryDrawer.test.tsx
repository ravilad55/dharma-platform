import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { PortalRole } from "@/features/auth/roles";
import { problem } from "@/features/catalog/testData";
import type { ProductScope } from "@/features/catalog/types";
import { installFakeLocks } from "@/test/fakeLocks";
import { renderAsSignedIn } from "@/test/render";

import { inventoryApi } from "./api";
import { InventoryDrawer } from "./InventoryDrawer";
import { detail, inventoryItem, movement, movementPage, notConfiguredItem } from "./testData";

vi.mock("./api", () => ({
  inventoryApi: { get: vi.fn(), listMovements: vi.fn(), sendStockChange: vi.fn() },
}));

const adminScope: ProductScope = { kind: "admin" };
const ownerScope: ProductScope = { kind: "shop", shopId: "shop-1" };
const product = { id: "prod-1", name: "Clay diya", sku: "DIYA-1", shopName: "Lakshmi Stores" };

function renderDrawer(scope: ProductScope = adminScope) {
  const role = scope.kind === "admin" ? PortalRole.Admin : PortalRole.PoojaShop;
  const onClose = vi.fn();
  const view = renderAsSignedIn(
    <InventoryDrawer scope={scope} product={product} onClose={onClose} />,
    [role],
  );
  return { ...view, onClose };
}

async function openHistory(user: ReturnType<typeof userEvent.setup>) {
  await user.click(screen.getByRole("tab", { name: "Movement history" }));
  return screen.findByRole("table", { name: "Stock movements" });
}

function rowOf(number: number) {
  return screen.getByText(`#${number}`).closest("tr")!;
}

const lastQuery = () => vi.mocked(inventoryApi.listMovements).mock.lastCall?.[2];

// The drawer turns stock changes off without Web Locks; these tests are about reading stock.
beforeEach(() => {
  window.localStorage.clear();
  installFakeLocks();
});

describe("InventoryDrawer overview", () => {
  beforeEach(() => {
    vi.mocked(inventoryApi.get).mockReset();
    vi.mocked(inventoryApi.listMovements).mockReset().mockResolvedValue(movementPage([]));
  });

  it("shows the quantities, unit, threshold and status of configured stock", async () => {
    vi.mocked(inventoryApi.get).mockResolvedValue(detail(inventoryItem()));
    renderDrawer();

    expect(screen.getByRole("status", { name: "Loading stock details" })).toBeInTheDocument();
    expect(
      await screen.findByRole("region", { name: "On hand" }, { timeout: 5000 }),
    ).toHaveTextContent("62packs");
    expect(screen.getByRole("region", { name: "Reserved" })).toHaveTextContent("5packs");
    expect(screen.getByRole("region", { name: "Available" })).toHaveTextContent("57packs");
    expect(screen.queryByRole("region", { name: "Shortage" })).toBeNull();
    expect(screen.getByLabelText("Stock status: In stock")).toBeInTheDocument();
    expect(screen.getByText("Pack")).toBeInTheDocument();
    expect(screen.getByText("10 packs")).toBeInTheDocument();
    expect(screen.getByTestId("inventory-version")).toHaveTextContent("v1-638700000000000000");
    expect(screen.getByRole("dialog", { name: "Stock: Clay diya" })).toHaveTextContent(
      "Lakshmi Stores",
    );
    expect(inventoryApi.get).toHaveBeenCalledWith(adminScope, "prod-1", expect.anything());
    // The history is only read once its tab is opened.
    expect(inventoryApi.listMovements).not.toHaveBeenCalled();
  });

  it("shows a product without opening stock as not configured, never as 0", async () => {
    vi.mocked(inventoryApi.get).mockResolvedValue(detail(notConfiguredItem()));
    renderDrawer();

    const notice = await screen.findByRole("note");
    expect(notice).toHaveTextContent("Not configured");
    expect(notice).toHaveTextContent("Opening stock must be configured");
    expect(screen.getByLabelText("Stock status: Not configured")).toBeInTheDocument();
    expect(screen.queryByRole("region", { name: "On hand" })).toBeNull();
    expect(screen.queryByRole("region", { name: "Available" })).toBeNull();
    expect(screen.queryByText("0")).toBeNull();
    expect(screen.queryByTestId("inventory-version")).toBeNull();
  });

  it("keeps on-hand and available apart when nothing is available", async () => {
    vi.mocked(inventoryApi.get).mockResolvedValue(
      detail(inventoryItem({ onHand: 4, reserved: 4, available: 0, stockStatus: "out_of_stock" })),
    );
    renderDrawer();

    expect(await screen.findByRole("region", { name: "Available" })).toHaveTextContent("0packs");
    expect(screen.getByRole("region", { name: "On hand" })).toHaveTextContent("4packs");
    expect(screen.getByLabelText("Stock status: Out of stock")).toBeInTheDocument();
    expect(screen.getByRole("note")).toHaveTextContent(
      "No packs are available. The 4 on hand are all reserved.",
    );
  });

  it("shows the low-stock state the server reports", async () => {
    vi.mocked(inventoryApi.get).mockResolvedValue(
      detail(
        inventoryItem({
          onHand: 8,
          reserved: 0,
          available: 8,
          unit: "piece",
          stockStatus: "low_stock",
        }),
      ),
    );
    renderDrawer();

    expect(await screen.findByLabelText("Stock status: Low stock")).toBeInTheDocument();
    expect(screen.getByRole("note")).toHaveTextContent(
      "Available stock is at or below the warning threshold of 10 pieces.",
    );
  });

  it("shows configured stock also when no ETag could be read", async () => {
    vi.mocked(inventoryApi.get).mockResolvedValue({ item: inventoryItem(), etag: null });
    renderDrawer();
    expect(await screen.findByRole("region", { name: "On hand" })).toHaveTextContent("62");
  });

  it("shows an error with a retry, without the server's text", async () => {
    const user = userEvent.setup();
    vi.mocked(inventoryApi.get)
      .mockRejectedValueOnce(problem(500, "boom"))
      .mockResolvedValueOnce(detail(inventoryItem()));
    renderDrawer();

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Could not load the stock of this product");
    expect(alert).not.toHaveTextContent("server detail");
    await user.click(within(alert).getByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("region", { name: "On hand" })).toBeInTheDocument();
  });

  it("explains a refused read", async () => {
    vi.mocked(inventoryApi.get).mockRejectedValue(problem(403, "forbidden"));
    renderDrawer();
    expect(await screen.findByRole("alert")).toHaveTextContent(
      "You do not have permission to perform this action.",
    );
  });

  it("reads an owner's stock through the owner's shop only", async () => {
    vi.mocked(inventoryApi.get).mockResolvedValue(detail(inventoryItem()));
    renderDrawer(ownerScope);
    await screen.findByRole("region", { name: "On hand" });
    expect(inventoryApi.get).toHaveBeenCalledWith(ownerScope, "prod-1", expect.anything());
    expect(screen.getByRole("dialog", { name: "Stock: Clay diya" })).not.toHaveTextContent(
      "Lakshmi Stores",
    );
  });

  it("closes", async () => {
    const user = userEvent.setup();
    vi.mocked(inventoryApi.get).mockResolvedValue(detail(inventoryItem()));
    const { onClose } = renderDrawer();
    await user.click(screen.getByRole("button", { name: "Close stock details" }));
    expect(onClose).toHaveBeenCalled();
  });
});

describe("InventoryDrawer movement history", () => {
  const history = [
    movement({
      id: "m5",
      number: 5,
      type: "wastage",
      reason: "wilted",
      onHandBefore: 59,
      onHandDelta: -1,
      onHandAfter: 58,
      actor: "admin",
      actorName: "Asha Admin",
      note: "Evening check",
      occurredAtUtc: "2026-12-16T12:00:00+00:00",
    }),
    movement({
      id: "m4",
      number: 4,
      type: "damage",
      reason: "broken",
      onHandBefore: 62,
      onHandDelta: -3,
      onHandAfter: 59,
      occurredAtUtc: "2026-12-16T11:00:00+00:00",
    }),
    movement({
      id: "m3",
      number: 3,
      type: "adjustment",
      reason: "found",
      onHandBefore: 60,
      onHandDelta: 2,
      onHandAfter: 62,
      note: "Behind the shelf",
      occurredAtUtc: "2026-12-16T10:30:00+00:00",
    }),
    movement({
      id: "m2",
      number: 2,
      type: "receipt",
      onHandBefore: 10,
      onHandDelta: 50,
      onHandAfter: 60,
      referenceNumber: "INV-20261216-001",
      occurredAtUtc: "2026-12-16T10:15:00+00:00",
    }),
    movement({ id: "m1", number: 1, onHandDelta: 10, onHandAfter: 10 }),
  ];

  beforeEach(() => {
    vi.mocked(inventoryApi.get).mockReset().mockResolvedValue(detail(inventoryItem()));
    vi.mocked(inventoryApi.listMovements).mockReset();
  });

  it("shows each movement type with its signed change, reason, note and actor name", async () => {
    const user = userEvent.setup();
    vi.mocked(inventoryApi.listMovements).mockResolvedValue(movementPage(history));
    renderDrawer();
    await openHistory(user);

    expect(lastQuery()).toEqual({ page: 1, pageSize: 20, types: [], includeReservations: false });
    const wastage = within(rowOf(5));
    expect(wastage.getByText("Wastage")).toBeInTheDocument();
    expect(wastage.getByText("Wilted")).toBeInTheDocument();
    expect(wastage.getByText("Evening check")).toBeInTheDocument();
    expect(wastage.getByText("Asha Admin")).toBeInTheDocument();
    expect(wastage.getByText("Administrator")).toBeInTheDocument();

    const damage = within(rowOf(4));
    expect(damage.getByText("Damage")).toBeInTheDocument();
    expect(damage.getByText("Broken")).toBeInTheDocument();
    expect(rowOf(4)).toHaveTextContent("\u22123removed");
    expect(rowOf(4)).toHaveTextContent("62 → 59");

    expect(within(rowOf(3)).getByText("Adjustment")).toBeInTheDocument();
    expect(rowOf(3)).toHaveTextContent("+2added");

    const receipt = within(rowOf(2));
    expect(receipt.getByText("Receipt")).toBeInTheDocument();
    expect(receipt.getByText("Reference INV-20261216-001")).toBeInTheDocument();
    expect(rowOf(2)).toHaveTextContent("+50added");

    expect(within(rowOf(1)).getByText("Opening stock")).toBeInTheDocument();
    expect(within(rowOf(1)).getByText("Shop owner")).toBeInTheDocument();
  });

  it("never shows an actor name to a shop owner", async () => {
    const user = userEvent.setup();
    vi.mocked(inventoryApi.listMovements).mockResolvedValue(movementPage(history));
    renderDrawer(ownerScope);
    await openHistory(user);

    expect(inventoryApi.listMovements).toHaveBeenCalledWith(
      ownerScope,
      "prod-1",
      expect.anything(),
      expect.anything(),
    );
    // Even if a name arrived, the owner's view names the role only (doc 28 D5).
    expect(screen.queryByText("Asha Admin")).toBeNull();
    expect(within(rowOf(5)).getByText("Dharma administrator")).toBeInTheDocument();
  });

  it("pages on the server", async () => {
    const user = userEvent.setup();
    vi.mocked(inventoryApi.listMovements).mockImplementation((_scope, _id, query) =>
      Promise.resolve(movementPage(query.page === 1 ? history : [history[0]!], query.page, 20, 45)),
    );
    renderDrawer();
    await openHistory(user);

    expect(screen.getByText("1–20 of 45")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Go to next page" }));
    await waitFor(() =>
      expect(lastQuery()).toEqual({ page: 2, pageSize: 20, types: [], includeReservations: false }),
    );
    expect(await screen.findByText("21–40 of 45")).toBeInTheDocument();
  });

  it("filters by movement type and starts again on page 1", async () => {
    const user = userEvent.setup();
    vi.mocked(inventoryApi.listMovements).mockResolvedValue(movementPage(history, 1, 20, 45));
    renderDrawer();
    await openHistory(user);
    await user.click(screen.getByRole("button", { name: "Go to next page" }));
    await waitFor(() => expect(lastQuery()?.page).toBe(2));

    await user.click(screen.getByRole("combobox", { name: "Movement type" }));
    await user.click(await screen.findByRole("option", { name: "Damage" }));
    await user.click(screen.getByRole("button", { name: "Apply filters" }));

    await waitFor(() =>
      expect(lastQuery()).toEqual({
        page: 1,
        pageSize: 20,
        types: ["damage"],
        includeReservations: false,
      }),
    );
  });

  it("sends a time range with the browser's offset", async () => {
    const user = userEvent.setup();
    vi.mocked(inventoryApi.listMovements).mockResolvedValue(movementPage(history));
    renderDrawer();
    await openHistory(user);

    fireEvent.change(screen.getByLabelText("From"), { target: { value: "2026-12-01T00:00" } });
    fireEvent.change(screen.getByLabelText("To"), { target: { value: "2026-12-16T09:30" } });
    await user.click(screen.getByRole("button", { name: "Apply filters" }));

    await waitFor(() => expect(lastQuery()?.to).toBeDefined());
    const query = lastQuery()!;
    expect(query.from).toMatch(/^2026-12-01T00:00:00[+-]\d{2}:\d{2}$/);
    expect(query.to).toMatch(/^2026-12-16T09:30:00[+-]\d{2}:\d{2}$/);
    expect(new Date(query.from!).getTime()).toBe(new Date(2026, 11, 1).getTime());
  });

  it("refuses a range whose end is not after its start, without asking the server", async () => {
    const user = userEvent.setup();
    vi.mocked(inventoryApi.listMovements).mockResolvedValue(movementPage(history));
    renderDrawer();
    await openHistory(user);
    const calls = vi.mocked(inventoryApi.listMovements).mock.calls.length;

    fireEvent.change(screen.getByLabelText("From"), { target: { value: "2026-12-16T10:00" } });
    fireEvent.change(screen.getByLabelText("To"), { target: { value: "2026-12-16T10:00" } });
    await user.click(screen.getByRole("button", { name: "Apply filters" }));

    expect(await screen.findByText("The end must be later than the start.")).toBeInTheDocument();
    expect(vi.mocked(inventoryApi.listMovements).mock.calls.length).toBe(calls);
  });

  it("explains an empty history", async () => {
    const user = userEvent.setup();
    vi.mocked(inventoryApi.listMovements).mockResolvedValue(movementPage([]));
    renderDrawer();
    await user.click(screen.getByRole("tab", { name: "Movement history" }));
    expect(await screen.findByText("No stock movements yet")).toBeInTheDocument();
    expect(screen.getByText("Stock changes will appear here.")).toBeInTheDocument();
  });

  it("explains that a product without opening stock has no history", async () => {
    const user = userEvent.setup();
    vi.mocked(inventoryApi.get).mockResolvedValue(detail(notConfiguredItem()));
    vi.mocked(inventoryApi.listMovements).mockResolvedValue(movementPage([]));
    renderDrawer();
    await screen.findByRole("note");
    await user.click(screen.getByRole("tab", { name: "Movement history" }));
    expect(
      await screen.findByText("This product has no opening stock yet, so it has no history."),
    ).toBeInTheDocument();
  });

  it("shows a failure with a retry", async () => {
    const user = userEvent.setup();
    vi.mocked(inventoryApi.listMovements)
      .mockRejectedValueOnce(problem(500, "boom"))
      .mockResolvedValueOnce(movementPage(history));
    renderDrawer();
    await user.click(screen.getByRole("tab", { name: "Movement history" }));

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Something went wrong. Please try again.");
    await user.click(within(alert).getByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("table", { name: "Stock movements" })).toBeInTheDocument();
  });

  it("keeps the filters when switching back to the overview", async () => {
    const user = userEvent.setup();
    vi.mocked(inventoryApi.listMovements).mockResolvedValue(movementPage(history));
    renderDrawer();
    await openHistory(user);
    await user.click(screen.getByRole("combobox", { name: "Movement type" }));
    await user.click(await screen.findByRole("option", { name: "Receipt" }));
    await user.click(screen.getByRole("button", { name: "Apply filters" }));
    await waitFor(() => expect(lastQuery()?.types).toEqual(["receipt"]));

    await user.click(screen.getByRole("tab", { name: "Overview" }));
    await user.click(screen.getByRole("tab", { name: "Movement history" }));
    expect(screen.getByRole("combobox", { name: "Movement type" })).toHaveTextContent("Receipt");
    expect(lastQuery()?.types).toEqual(["receipt"]);
  });
});

/** Doc 28-B §10.4: what is shown of the stock of orders, and that no customer can be recognised. */
describe("InventoryDrawer movement history with orders", () => {
  const dispatched = movement({
    id: "m6",
    number: 6,
    type: "dispatched",
    onHandBefore: 62,
    onHandDelta: -3,
    onHandAfter: 59,
    reservedDelta: -3,
    orderId: "order-2",
    orderNumber: "DH-2002",
  });
  const released = movement({
    id: "m4",
    number: 4,
    type: "released",
    reason: "order_cancelled",
    onHandBefore: 62,
    onHandDelta: 0,
    onHandAfter: 62,
    reservedDelta: -2,
    actor: "customer",
    // The server never sends this. If it did, the page must not show it.
    actorName: "Kavya Customer",
    orderId: "order-1",
    orderNumber: "DH-1001",
  });
  const expired = movement({
    ...released,
    id: "m5",
    number: 5,
    reason: "reservation_expired",
    actor: "system",
    actorName: null,
  });
  const reserved = movement({
    ...released,
    id: "m3",
    number: 3,
    type: "reserved",
    reason: null,
    reservedDelta: 2,
    reservedAfter: 2,
  });
  const receipt = movement({ id: "m2", number: 2, type: "receipt", onHandDelta: 50 });
  const opening = movement({ id: "m1", number: 1 });
  const isReservation = (type: string) => type === "reserved" || type === "released";

  /** Answers like the server: hides reservations, and refuses their types without the parameter. */
  function serveHistory() {
    const all = [dispatched, expired, released, reserved, receipt, opening];
    vi.mocked(inventoryApi.listMovements).mockImplementation((_scope, _id, query) => {
      if (!query.includeReservations && query.types.some(isReservation))
        return Promise.reject(problem(400, "inventory_query_invalid"));
      const rows = all.filter(
        (row) =>
          (query.includeReservations || !isReservation(row.type)) &&
          (query.types.length === 0 || query.types.some((type) => type === row.type)),
      );
      return Promise.resolve(movementPage(rows, query.page, query.pageSize, rows.length + 20));
    });
  }
  const calls = () => vi.mocked(inventoryApi.listMovements).mock.calls.length;
  const control = () => screen.getByRole("switch", { name: "Show reservations" });

  async function chooseType(user: ReturnType<typeof userEvent.setup>, name: string) {
    await user.click(screen.getByRole("combobox", { name: "Movement type" }));
    await user.click(await screen.findByRole("option", { name }));
    await user.click(screen.getByRole("button", { name: "Apply filters" }));
  }

  beforeEach(() => {
    vi.mocked(inventoryApi.get).mockReset().mockResolvedValue(detail(inventoryItem()));
    vi.mocked(inventoryApi.listMovements).mockReset();
    serveHistory();
  });

  it("hides reservations at first, shows dispatches, and loads the rest with one request", async () => {
    const user = userEvent.setup();
    renderDrawer();
    await openHistory(user);

    expect(control()).not.toBeChecked();
    expect(control()).toHaveAccessibleDescription(/Dispatched units are always shown/);
    expect(lastQuery()).toEqual({ page: 1, pageSize: 20, types: [], includeReservations: false });
    expect(calls()).toBe(1);
    expect(within(rowOf(6)).getByText("Dispatched")).toBeInTheDocument();
    expect(within(rowOf(6)).getByText("Order DH-2002")).toBeInTheDocument();
    expect(rowOf(6)).toHaveTextContent("\u22123removedReserved \u22123");
    expect(screen.queryByText("#3")).toBeNull();
    expect(screen.queryByText("#4")).toBeNull();

    await user.click(control());
    expect(await screen.findByText("#3")).toBeInTheDocument();
    expect(control()).toBeChecked();
    expect(lastQuery()).toEqual({ page: 1, pageSize: 20, types: [], includeReservations: true });
    expect(calls()).toBe(2);
    expect(within(rowOf(3)).getByText("Reserved", { exact: true })).toBeInTheDocument();
    expect(rowOf(3)).toHaveTextContent("0no changeReserved +2");
    expect(within(rowOf(4)).getByText("Released")).toBeInTheDocument();
    expect(within(rowOf(4)).getByText("Order cancelled")).toBeInTheDocument();
    expect(within(rowOf(4)).getByText("Order DH-1001")).toBeInTheDocument();
    expect(within(rowOf(5)).getByText("Reservation expired")).toBeInTheDocument();
    expect(within(rowOf(5)).getByText("System")).toBeInTheDocument();

    await user.click(control());
    await waitFor(() => expect(screen.queryByText("#3")).toBeNull());
    expect(control()).not.toBeChecked();
    expect(lastQuery()).toEqual({ page: 1, pageSize: 20, types: [], includeReservations: false });
    expect(within(rowOf(6)).getByText("Dispatched")).toBeInTheDocument();
  });

  it.each([
    ["an administrator", adminScope],
    ["a shop owner", ownerScope],
  ])("never shows a customer's name to %s", async (_who, scope) => {
    const user = userEvent.setup();
    renderDrawer(scope);
    await openHistory(user);
    await user.click(control());
    await screen.findByText("#4");

    expect(within(rowOf(4)).getByText("Customer")).toBeInTheDocument();
    expect(document.body).not.toHaveTextContent("Kavya");
  });

  it("switches reservations on when one of their types is chosen, and gives the type up when they are switched off", async () => {
    const user = userEvent.setup();
    renderDrawer();
    await openHistory(user);

    await chooseType(user, "Reserved");
    await waitFor(() =>
      expect(lastQuery()).toEqual({
        page: 1,
        pageSize: 20,
        types: ["reserved"],
        includeReservations: true,
      }),
    );
    await waitFor(() => expect(control()).toBeChecked());
    expect(calls()).toBe(2);

    await user.click(control());
    await waitFor(() =>
      expect(lastQuery()).toEqual({
        page: 1,
        pageSize: 20,
        types: [],
        includeReservations: false,
      }),
    );
    expect(screen.getByRole("combobox", { name: "Movement type" })).not.toHaveTextContent(/\w/);
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("keeps reservations while filtering and paging, starts on page 1 when switched, and Clear restores the default", async () => {
    const user = userEvent.setup();
    renderDrawer();
    await openHistory(user);
    await user.click(screen.getByRole("button", { name: "Go to next page" }));
    await waitFor(() => expect(lastQuery()?.page).toBe(2));

    await user.click(control());
    await waitFor(() => expect(lastQuery()).toMatchObject({ page: 1, includeReservations: true }));
    await waitFor(() =>
      expect(screen.getByRole("button", { name: "Go to next page" })).toBeEnabled(),
    );
    await user.click(screen.getByRole("button", { name: "Go to next page" }));
    await waitFor(() => expect(lastQuery()).toMatchObject({ page: 2, includeReservations: true }));
    await chooseType(user, "Dispatched");
    await waitFor(() =>
      expect(lastQuery()).toMatchObject({
        page: 1,
        types: ["dispatched"],
        includeReservations: true,
      }),
    );

    // A type that is not a reservation stays when they are switched off.
    await user.click(control());
    await waitFor(() =>
      expect(lastQuery()).toMatchObject({ types: ["dispatched"], includeReservations: false }),
    );

    await user.click(control());
    await user.click(screen.getByRole("button", { name: "Clear" }));
    await waitFor(() => expect(control()).not.toBeChecked());
    expect(screen.getByRole("combobox", { name: "Movement type" })).not.toHaveTextContent(/\w/);
  });

  it("shows types, reasons and actors it does not know without failing", async () => {
    const user = userEvent.setup();
    vi.mocked(inventoryApi.listMovements).mockResolvedValue(
      movementPage([
        movement({ id: "x3", number: 3, type: "unknown", reason: "unopened_return" }),
        movement({ id: "x2", number: 2, type: "customer_return", actor: "courier" }),
        movement({ id: "x1", number: 1, type: "constructor", reason: "toString" }),
      ]),
    );
    renderDrawer();
    await openHistory(user);

    expect(within(rowOf(3)).getByText("Unknown type")).toBeInTheDocument();
    expect(within(rowOf(3)).getByText("Unknown reason (unopened_return)")).toBeInTheDocument();
    expect(within(rowOf(2)).getByText("Unknown type (customer_return)")).toBeInTheDocument();
    expect(within(rowOf(2)).getByText("Unknown")).toBeInTheDocument();
    expect(within(rowOf(1)).getByText("Unknown type (constructor)")).toBeInTheDocument();
  });

  it("explains a failure after switching, and recovers", async () => {
    const user = userEvent.setup();
    renderDrawer();
    await openHistory(user);
    vi.mocked(inventoryApi.listMovements).mockRejectedValueOnce(problem(500, "boom"));
    await user.click(control());

    const alert = await screen.findByRole("alert");
    await user.click(within(alert).getByRole("button", { name: "Try again" }));
    expect(await screen.findByText("#3")).toBeInTheDocument();
  });
});
