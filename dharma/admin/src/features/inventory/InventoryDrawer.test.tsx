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

    expect(lastQuery()).toEqual({ page: 1, pageSize: 20, types: [] });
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
    await waitFor(() => expect(lastQuery()).toEqual({ page: 2, pageSize: 20, types: [] }));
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

    await waitFor(() => expect(lastQuery()).toEqual({ page: 1, pageSize: 20, types: ["damage"] }));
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
