import { type BoundFunctions, type queries, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { PortalRole } from "@/features/auth/roles";
import type { ProductScope } from "@/features/catalog/types";
import { shopAdminApi } from "@/features/shops/api";
import { partnerView } from "@/features/shops/testData";
import type { FakeLockManager } from "@/test/fakeLocks";
import { installFakeLocks } from "@/test/fakeLocks";
import { renderAsSignedIn } from "@/test/render";

import { inventoryApi } from "./api";
import { InventoryDrawer } from "./InventoryDrawer";
import { pendingStorageKey, readArchive, readPending } from "./pendingOperations";
import { productLockName } from "./productLock";
import { detail, inventoryItem, movement, movementPage, notConfiguredItem } from "./testData";
import { networkFailure, problem, problemWithTrace } from "./testErrors";
import type { InventoryItem, StockChangeResult, StockCountRecord } from "./types";

vi.mock("./api", () => ({
  inventoryApi: { get: vi.fn(), listMovements: vi.fn(), sendStockChange: vi.fn() },
}));
vi.mock("@/features/shops/api", () => ({ shopAdminApi: { get: vi.fn() } }));

const adminScope: ProductScope = { kind: "admin" };
const ownerScope: ProductScope = { kind: "shop", shopId: "shop-1" };
const product = { id: "prod-1", name: "Clay diya", sku: "DIYA-1", shopName: "Lakshmi Stores" };
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;
const send = vi.mocked(inventoryApi.sendStockChange);
const get = vi.mocked(inventoryApi.get);
const listMovements = vi.mocked(inventoryApi.listMovements);
let locks: FakeLockManager;

type User = ReturnType<typeof userEvent.setup>;
type Scope = BoundFunctions<typeof queries>;

const v1 = "v1-638700000000000000";
const v2 = "v1-638700000000000777";
/** 100 packs on hand, 20 of them reserved for orders, 80 available. */
const stock = inventoryItem({ onHand: 100, reserved: 20, available: 80, version: v1 });

function renderDrawer(scope: ProductScope = adminScope) {
  const role = scope.kind === "admin" ? PortalRole.Admin : PortalRole.PoojaShop;
  return renderAsSignedIn(<InventoryDrawer scope={scope} product={product} onClose={vi.fn()} />, [
    role,
  ]);
}

/** StockCountDto: a difference writes one `adjustment` with the reason `stock_count`; none writes nothing. */
function countAnswer(expected: number, counted: number, note: string | null = null) {
  const difference = counted - expected;
  const count: StockCountRecord = {
    id: "count-41",
    expectedQuantity: expected,
    countedQuantity: counted,
    difference,
    note,
  };
  const version = difference === 0 ? v1 : v2;
  const result: StockChangeResult = {
    productId: "prod-1",
    shopId: "shop-1",
    onHand: counted,
    reserved: 20,
    available: counted - 20,
    updatedAtUtc: "2026-12-18T10:00:01+00:00",
    version,
    movements:
      difference === 0
        ? []
        : [
            {
              id: "mov-9",
              number: 9,
              type: "adjustment",
              reason: "stock_count",
              onHandBefore: expected,
              onHandDelta: difference,
              onHandAfter: counted,
              reservedDelta: 0,
              reservedAfter: 20,
              referenceNumber: null,
              note,
              actor: "admin",
            },
          ],
    count,
  };
  return { result, etag: `"${version}"` };
}

function stockBeforeAndAfterSend(before: InventoryItem, after: InventoryItem) {
  get.mockImplementation(() =>
    Promise.resolve(detail(send.mock.calls.length > 0 ? after : before)),
  );
}

async function openCount(user: User) {
  await user.click(await screen.findByRole("button", { name: "Physical stock count" }));
  return within(await screen.findByRole("dialog", { name: "Physical stock count" }));
}

const countedField = (form: Scope) =>
  form.getByRole("textbox", { name: /^Counted quantity \(packs\)/ });
const noteField = (form: Scope) => form.getByRole("textbox", { name: /^Note/ });
const preview = (form: Scope) => form.getByRole("status", { name: "Count preview" });

async function review(user: User, form: Scope) {
  await user.click(form.getByRole("button", { name: "Review" }));
}

async function confirmCount(user: User) {
  const confirm = within(await screen.findByRole("dialog", { name: "Confirm stock count" }));
  await user.click(confirm.getByRole("button", { name: "Record stock count" }));
  return confirm;
}

beforeEach(() => {
  window.localStorage.clear();
  locks = installFakeLocks()!;
  get.mockReset().mockResolvedValue(detail(stock));
  listMovements.mockReset().mockResolvedValue(movementPage([]));
  send.mockReset();
  vi.mocked(shopAdminApi.get)
    .mockReset()
    .mockResolvedValue(partnerView({ id: "shop-1", operatedBy: "dharma" }));
});

describe("Physical stock count form", () => {
  it("is not offered before opening stock", async () => {
    get.mockResolvedValue(detail(notConfiguredItem()));
    renderDrawer();
    expect(await screen.findByRole("button", { name: "Set opening stock" })).toBeEnabled();
    expect(screen.queryByRole("button", { name: "Physical stock count" })).toBeNull();
  });

  it("is offered to administrators and shop owners for configured stock", async () => {
    const first = renderDrawer();
    expect(await screen.findByRole("button", { name: "Physical stock count" })).toBeEnabled();
    first.unmount();
    renderDrawer(ownerScope);
    expect(await screen.findByRole("button", { name: "Physical stock count" })).toBeEnabled();
  });

  it("shows the recorded figures read-only and asks only for the counted quantity and a note", async () => {
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    const figures = form.getByRole("note", { name: "Recorded stock" });
    for (const [label, value] of [
      ["Product", "Clay diya"],
      ["Unit", "Pack"],
      ["Expected on hand", "100 packs"],
      ["Reserved for orders", "20 packs"],
      ["Available", "80 packs"],
      ["Stock status", "In stock"],
      ["Stock version", v1],
    ]) {
      expect(within(figures).getByText(label!).nextElementSibling).toHaveTextContent(value!);
    }
    expect(within(figures).getByLabelText("Stock status: In stock")).toBeInTheDocument();
    expect(
      form.getByText(
        "The expected quantity is the current quantity recorded in Dharma. Enter the quantity physically counted in the shop.",
      ),
    ).toBeInTheDocument();
    // Nothing else can be entered: no unit, expected quantity, type, reason or batch.
    expect(form.getAllByRole("textbox").map((box) => box.getAttribute("name"))).toEqual([
      "countedQuantity",
      "note",
    ]);
    expect(form.queryAllByRole("radio")).toEqual([]);
    expect(form.queryByRole("combobox")).toBeNull();
    expect(countedField(form)).toHaveValue("");
  });

  it("refuses an empty count instead of reading it as 0", async () => {
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    await review(user, form);
    expect(countedField(form)).toHaveAccessibleDescription(
      "Counted quantity is required. Enter 0 if the shelf is empty.",
    );
    expect(send).not.toHaveBeenCalled();
  });

  it.each([
    ["1.5", "Enter a whole number of pieces or packs."],
    ["-1", "Enter a number from 0 to 1000000."],
    ["abc", "Enter a whole number of pieces or packs."],
    ["1e2", "Enter a whole number of pieces or packs."],
    ["1000001", "Enter a number from 0 to 1000000."],
  ])("refuses %j without rounding", async (text, message) => {
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    await user.type(countedField(form), text);
    await review(user, form);
    expect(countedField(form)).toHaveAccessibleDescription(message);
    expect(screen.queryByRole("dialog", { name: "Confirm stock count" })).toBeNull();
  });

  it("previews the difference in words for an increase, a decrease and no difference", async () => {
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    expect(preview(form)).toHaveTextContent("Difference: enter the counted quantity first.");
    await user.type(countedField(form), "103");
    expect(preview(form)).toHaveTextContent(
      "Expected 100 packs, counted 103 packs. Difference: +3 packs. Stock will increase by 3 packs.",
    );
    await user.clear(countedField(form));
    await user.type(countedField(form), "96");
    expect(preview(form)).toHaveTextContent(
      "Difference: \u22124 packs. Stock will decrease by 4 packs.",
    );
    await user.clear(countedField(form));
    await user.type(countedField(form), "100");
    expect(preview(form)).toHaveTextContent(
      "Difference: 0 packs. No stock adjustment is required. The physical count will still be recorded.",
    );
    expect(noteField(form)).not.toBeRequired();
  });

  it("requires a note for a difference, in the server's words", async () => {
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    await user.type(countedField(form), "96");
    expect(noteField(form)).toBeRequired();
    await review(user, form);
    expect(noteField(form)).toHaveAccessibleDescription(
      "Explain the difference in a note: 100 units were expected and 96 were counted.",
    );
    await user.type(noteField(form), "Call 98765 43210");
    await review(user, form);
    expect(noteField(form)).toHaveAccessibleDescription(/Leave out phone numbers/);
    expect(send).not.toHaveBeenCalled();
  });

  it("requires an administrator's note in a partner shop even without a difference", async () => {
    vi.mocked(shopAdminApi.get).mockResolvedValue(
      partnerView({ id: "shop-1", operatedBy: "partner" }),
    );
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    expect(await form.findByText(/This shop is run by a partner/)).toBeInTheDocument();
    await user.type(countedField(form), "100");
    await review(user, form);
    expect(noteField(form)).toHaveAccessibleDescription(
      "Explain this change in a note. The shop owner can read it.",
    );
    expect(send).not.toHaveBeenCalled();
  });

  it("refuses a count below the reserved units before sending, and allows exactly the reserved units", async () => {
    send.mockResolvedValue(countAnswer(100, 20, "Only reserved packs left"));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    await user.type(countedField(form), "19");
    expect(preview(form)).toHaveTextContent(
      "The count cannot be lower than the 20 packs reserved for orders.",
    );
    await user.type(noteField(form), "Short");
    await review(user, form);
    expect(countedField(form)).toHaveAccessibleDescription(
      "The count cannot be lower than the 20 packs reserved for orders. Check the count, or the orders that hold these units.",
    );
    expect(screen.queryByRole("dialog", { name: "Confirm stock count" })).toBeNull();

    await user.clear(countedField(form));
    await user.type(countedField(form), "20");
    await user.clear(noteField(form));
    await user.type(noteField(form), "Only reserved packs left");
    await review(user, form);
    await confirmCount(user);
    await screen.findByText(/^Stock count recorded/);
    expect(send.mock.calls[0]![3]).toStrictEqual({
      countedQuantity: 20,
      note: "Only reserved packs left",
    });
  });
});

describe("Recording a stock count", () => {
  it("confirms the count, sends key and If-Match, then reads the stock and history again", async () => {
    stockBeforeAndAfterSend(
      stock,
      inventoryItem({ onHand: 96, reserved: 20, available: 76, version: v2 }),
    );
    send.mockResolvedValue(countAnswer(100, 96, "Four packs missing"));
    const user = userEvent.setup();
    renderDrawer();
    await user.click(await screen.findByRole("tab", { name: "Movement history" }));
    await waitFor(() => expect(listMovements).toHaveBeenCalled());
    await user.click(screen.getByRole("tab", { name: "Overview" }));
    const form = await openCount(user);
    await user.type(countedField(form), "96");
    await user.type(noteField(form), "Four packs missing");
    await review(user, form);

    const confirm = within(await screen.findByRole("dialog", { name: "Confirm stock count" }));
    const rows = [
      ["Product", "Clay diya"],
      ["Unit", "Pack"],
      ["Expected on hand", "100 packs"],
      ["Physical count", "96 packs"],
      ["Difference", "\u22124 packs. Stock will decrease by 4 packs."],
      ["Reserved for orders", "20 packs (not changed)"],
      ["On hand afterwards", "96 packs, 76 available (estimate)"],
      ["Counted against version", v1],
      ["Note", "Four packs missing"],
    ];
    for (const [label, value] of rows) {
      expect(confirm.getByText(label!).nextElementSibling).toHaveTextContent(value!);
    }
    expect(send).not.toHaveBeenCalled();
    expect(localStorage.length).toBe(0);
    const movementReads = listMovements.mock.calls.length;
    await user.click(confirm.getByRole("button", { name: "Record stock count" }));

    const success = await screen.findByText(/^Stock count recorded/);
    expect(success).toHaveTextContent(
      `Stock count recorded: 100 expected, 96 counted, difference \u22124 packs. On hand is now 96 packs, 76 available. Count record count-41. Stock version ${v2}.`,
    );
    expect(send).toHaveBeenCalledTimes(1);
    const [scope, productId, operation, payload, key, ifMatch] = send.mock.calls[0]!;
    expect([scope, productId, operation]).toEqual([adminScope, "prod-1", "stock-count"]);
    expect(payload).toStrictEqual({ countedQuantity: 96, note: "Four packs missing" });
    expect(key).toMatch(uuid);
    expect(ifMatch).toBe(`"${v1}"`);
    expect(localStorage.length).toBe(0);
    await waitFor(() => expect(listMovements.mock.calls.length).toBeGreaterThan(movementReads));
    await waitFor(() => expect(screen.getByText("96")).toBeInTheDocument());
  });

  it("sends a shop owner's count of 0 to the owner's route", async () => {
    get.mockResolvedValue(
      detail(inventoryItem({ onHand: 3, reserved: 0, available: 3, version: v1 })),
    );
    send.mockResolvedValue({
      result: { ...countAnswer(3, 0, "Shelf empty").result, reserved: 0, available: 0 },
      etag: `"${v2}"`,
    });
    const user = userEvent.setup();
    renderDrawer(ownerScope);
    const form = await openCount(user);
    expect(form.queryByText(/run by a partner/)).toBeNull();
    await user.type(countedField(form), "0");
    await user.type(noteField(form), "Shelf empty");
    await review(user, form);
    await confirmCount(user);
    await screen.findByText(/^Stock count recorded/);
    expect(send).toHaveBeenCalledWith(
      ownerScope,
      "prod-1",
      "stock-count",
      { countedQuantity: 0, note: "Shelf empty" },
      expect.stringMatching(uuid),
      `"${v1}"`,
    );
  });

  it("uses the detail's ETag as it was sent, falling back to the body's version", async () => {
    get.mockResolvedValue({ item: stock, etag: `W/"${v1}"` });
    send.mockResolvedValue(countAnswer(100, 100));
    const user = userEvent.setup();
    const first = renderDrawer();
    let form = await openCount(user);
    await user.type(countedField(form), "100");
    await review(user, form);
    await confirmCount(user);
    await screen.findByText(/^Stock count recorded/);
    expect(send.mock.calls[0]![5]).toBe(`W/"${v1}"`);
    first.unmount();

    // A header that is not an entity tag is never stored: the body's version is used.
    get.mockResolvedValue({ item: stock, etag: "garbage" });
    renderDrawer();
    form = await openCount(user);
    await user.type(countedField(form), "100");
    await review(user, form);
    await confirmCount(user);
    await waitFor(() => expect(send).toHaveBeenCalledTimes(2));
    expect(send.mock.calls[1]![5]).toBe(`"${v1}"`);
  });

  it("records a count without a difference as a success that changed nothing", async () => {
    send.mockResolvedValue(countAnswer(100, 100));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    await user.type(countedField(form), "100");
    await review(user, form);
    const confirm = within(await screen.findByRole("dialog", { name: "Confirm stock count" }));
    expect(confirm.getByText("Difference").nextElementSibling).toHaveTextContent(
      "0 packs. No stock adjustment is required. The physical count will still be recorded.",
    );
    expect(confirm.getByText("Note").nextElementSibling).toHaveTextContent("None");
    await user.click(confirm.getByRole("button", { name: "Record stock count" }));

    expect(
      await screen.findByText(
        `Stock count recorded with no stock change: 100 packs counted, as expected. No movement was written and the stock version is unchanged. Count record count-41. Stock version ${v1}.`,
      ),
    ).toBeInTheDocument();
    expect(send.mock.calls[0]![3]).toStrictEqual({ countedQuantity: 100, note: null });
  });

  it("lets several counts without a difference be recorded one after another at the same version", async () => {
    send.mockResolvedValue(countAnswer(100, 100));
    const user = userEvent.setup();
    renderDrawer();
    for (let round = 0; round < 2; round++) {
      const form = await openCount(user);
      await user.type(countedField(form), "100");
      await review(user, form);
      await confirmCount(user);
      await screen.findByText(/^Stock count recorded with no stock change/);
      expect(screen.getByRole("button", { name: "Physical stock count" })).toBeEnabled();
    }
    expect(send).toHaveBeenCalledTimes(2);
    const [first, second] = send.mock.calls;
    expect(first![4]).not.toBe(second![4]);
    expect(first![5]).toBe(`"${v1}"`);
    expect(second![5]).toBe(`"${v1}"`);
  });
});

describe("Stock count and the stock version", () => {
  it("reads the stock again before sending and shows a new confirmation with the new difference", async () => {
    let current = stock;
    get.mockImplementation(() => Promise.resolve(detail(current)));
    send.mockResolvedValue(countAnswer(98, 96, "Recount"));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    await user.type(countedField(form), "96");
    await user.type(noteField(form), "Recount");
    await review(user, form);

    current = inventoryItem({ onHand: 98, reserved: 20, available: 78, version: v2 });
    const confirm = await confirmCount(user);
    expect(await confirm.findByText(/changed since you opened this form/)).toBeInTheDocument();
    expect(confirm.getByText("Expected on hand").nextElementSibling).toHaveTextContent("98 packs");
    expect(confirm.getByText("Difference").nextElementSibling).toHaveTextContent(
      "\u22122 packs. Stock will decrease by 2 packs.",
    );
    expect(confirm.getByText("Counted against version").nextElementSibling).toHaveTextContent(v2);
    expect(send).not.toHaveBeenCalled();
    expect(localStorage.length).toBe(0);

    await user.click(confirm.getByRole("button", { name: "Record stock count" }));
    await screen.findByText(/^Stock count recorded/);
    expect(send).toHaveBeenCalledTimes(1);
    expect(send.mock.calls[0]![5]).toBe(`"${v2}"`);
  });

  it("returns to the form when the new stock makes an unexplained count differ", async () => {
    let current = stock;
    get.mockImplementation(() => Promise.resolve(detail(current)));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    await user.type(countedField(form), "100");
    await review(user, form);
    current = inventoryItem({ onHand: 105, reserved: 20, available: 85, version: v2 });
    await confirmCount(user);

    const again = within(await screen.findByRole("dialog", { name: "Physical stock count" }));
    expect(
      await again.findByText(/so your count now differs from the recorded quantity/),
    ).toBeInTheDocument();
    expect(noteField(again)).toHaveAccessibleDescription(
      "Explain the difference in a note: 105 units were expected and 100 were counted.",
    );
    expect(send).not.toHaveBeenCalled();
  });

  it("explains 412, keeps nothing, reads the stock again and asks for a new count without resending", async () => {
    const after = inventoryItem({ onHand: 103, reserved: 20, available: 83, version: v2 });
    stockBeforeAndAfterSend(stock, after);
    send.mockRejectedValueOnce(problem(412, "version_mismatch"));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    await user.type(countedField(form), "96");
    await user.type(noteField(form), "Four packs missing");
    await review(user, form);
    await confirmCount(user);

    const again = within(await screen.findByRole("dialog", { name: "Physical stock count" }));
    expect(
      await again.findByText(
        /Nothing was recorded: the stock of this product was changed by someone else/,
      ),
    ).toBeInTheDocument();
    expect(countedField(again)).toHaveValue("");
    expect(countedField(again)).toHaveAccessibleDescription(
      "Count the shelf again and enter the new count.",
    );
    expect(localStorage.length).toBe(0);
    expect(screen.queryByRole("alert", { name: "Stock change not confirmed" })).toBeNull();
    // The figures are read again; nothing is sent by itself.
    expect(await again.findByText("103 packs")).toBeInTheDocument();
    expect(send).toHaveBeenCalledTimes(1);

    send.mockResolvedValueOnce(countAnswer(103, 101, "Two packs missing"));
    await user.type(countedField(again), "101");
    await user.type(noteField(again), "{Control>}a{/Control}Two packs missing");
    await review(user, again);
    await confirmCount(user);
    await screen.findByText(/^Stock count recorded/);
    expect(send).toHaveBeenCalledTimes(2);
    expect(send.mock.calls[1]![4]).not.toBe(send.mock.calls[0]![4]);
    expect(send.mock.calls[1]![5]).toBe(`"${v2}"`);
  });

  it("explains 428 and keeps nothing", async () => {
    send.mockRejectedValueOnce(problem(428, "precondition_required"));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    await user.type(countedField(form), "100");
    await review(user, form);
    await confirmCount(user);
    const again = within(await screen.findByRole("dialog", { name: "Physical stock count" }));
    expect(
      await again.findByText(/did not name the stock version it was made against/),
    ).toBeInTheDocument();
    expect(localStorage.length).toBe(0);
    expect(send).toHaveBeenCalledTimes(1);
  });

  it("shows the server's reserved-stock refusal on the counted quantity", async () => {
    send.mockRejectedValueOnce(problem(409, "quantity_exceeds_stock"));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    await user.type(countedField(form), "50");
    await user.type(noteField(form), "Half gone");
    await review(user, form);
    await confirmCount(user);
    const again = within(await screen.findByRole("dialog", { name: "Physical stock count" }));
    expect(await again.findByText(/Not enough stock for this change/)).toBeInTheDocument();
    expect(countedField(again)).toHaveAccessibleDescription(
      "Lower than the units reserved for orders. Check the count.",
    );
    expect(countedField(again)).toHaveValue("50");
    expect(localStorage.length).toBe(0);
  });
});

describe("Stock count and the shared request lifecycle", () => {
  it("keeps an unconfirmed count and resends exactly the same key, body and If-Match", async () => {
    send
      .mockRejectedValueOnce(problemWithTrace(503, "inventory_outcome_unknown", "00-count-503"))
      .mockResolvedValueOnce(countAnswer(100, 96, "Four packs missing"));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    await user.type(countedField(form), "96");
    await user.type(noteField(form), "Four packs missing");
    await review(user, form);
    await confirmCount(user);

    const notice = await screen.findByRole("alert", { name: "Stock change not confirmed" });
    expect(notice).toHaveTextContent("Not confirmed yet: Physical stock count of Clay diya");
    expect(notice).toHaveTextContent("Counted quantity96 packs");
    expect(notice).toHaveTextContent(`Counted against version"${v1}"`);
    expect(notice).toHaveTextContent("Support reference: 00-count-503");
    for (const name of [
      "Receive stock",
      "Adjust stock",
      "Write off stock",
      "Physical stock count",
    ]) {
      expect(screen.getByRole("button", { name })).toBeDisabled();
    }
    const stored = readPending(pendingStorageKey("user-1", adminScope, "prod-1", "stock-count"))!;
    expect(stored).toMatchObject({
      operation: "stock-count",
      payload: { countedQuantity: 96, note: "Four packs missing" },
      ifMatch: `"${v1}"`,
      status: "uncertain",
      lastFailure: { status: 503, code: "inventory_outcome_unknown", traceId: "00-count-503" },
    });

    // Even though the stock now reads as another version, the retry is not checked against it.
    get.mockResolvedValue(
      detail(inventoryItem({ onHand: 96, reserved: 20, available: 76, version: v2 })),
    );
    await user.click(within(notice).getByRole("button", { name: "Send again" }));
    await screen.findByText(/^Stock count recorded/);
    expect(send).toHaveBeenCalledTimes(2);
    expect(send.mock.calls[1]).toEqual(send.mock.calls[0]);
    expect(send.mock.calls[1]![5]).toBe(`"${v1}"`);
    expect(screen.getByRole("button", { name: "Physical stock count" })).toBeEnabled();
  });

  it("keeps a count after a network failure across a reload, with key, body and If-Match", async () => {
    send.mockRejectedValueOnce(networkFailure());
    const user = userEvent.setup();
    const first = renderDrawer();
    const form = await openCount(user);
    await user.type(countedField(form), "100");
    await review(user, form);
    await confirmCount(user);
    await screen.findByRole("alert", { name: "Stock change not confirmed" });
    const kept = readPending(pendingStorageKey("user-1", adminScope, "prod-1", "stock-count"));
    if (kept?.operation !== "stock-count") throw new Error("The count was not kept.");
    first.unmount();

    send.mockResolvedValueOnce(countAnswer(100, 100));
    renderDrawer();
    const notice = await screen.findByRole("alert", { name: "Stock change not confirmed" });
    await user.click(within(notice).getByRole("button", { name: "Send again" }));
    await screen.findByText(/^Stock count recorded with no stock change/);
    expect(send.mock.calls[1]).toEqual([
      adminScope,
      "prod-1",
      "stock-count",
      kept.payload,
      kept.key,
      kept.ifMatch,
    ]);
  });

  it("reviews a count's key conflict without claiming it failed, and archives it with its key", async () => {
    send.mockRejectedValue(problemWithTrace(409, "idempotency_conflict", "00-count-conflict"));
    listMovements.mockResolvedValue(
      movementPage([
        movement({
          id: "m-5",
          number: 5,
          type: "adjustment",
          reason: "stock_count",
          onHandBefore: 104,
          onHandDelta: -4,
          onHandAfter: 100,
        }),
        movement({
          id: "m-4",
          number: 4,
          type: "adjustment",
          reason: "found",
          onHandBefore: 100,
          onHandDelta: 4,
          onHandAfter: 104,
        }),
      ]),
    );
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    await user.type(countedField(form), "100");
    await review(user, form);
    await confirmCount(user);

    const notice = await screen.findByRole("alert", { name: "Stock change needs review" });
    expect(within(notice).queryByRole("button", { name: /Send again|Dismiss/ })).toBeNull();
    const original = readPending(pendingStorageKey("user-1", adminScope, "prod-1", "stock-count"))!;

    await user.click(within(notice).getByRole("button", { name: "Review and resolve" }));
    const dialog = within(await screen.findByRole("dialog", { name: "Review refused request" }));
    const request = dialog.getByRole("region", { name: "Original request" });
    expect(request).toHaveTextContent(original.key);
    expect(request).toHaveTextContent("Counted quantity100 packs");
    expect(request).toHaveTextContent(`"${v1}"`);
    expect(request).toHaveTextContent("Confirmed at");
    expect(dialog.getByText(/00-count-conflict/)).toBeInTheDocument();
    expect(dialog.getByRole("note", { name: "About stock counts" })).toHaveTextContent(
      /no difference changes no stock and writes no movement, so a missing stock-count adjustment below does not show that this count failed/,
    );
    const lines = within(
      await dialog.findByRole("region", { name: "Matching movements" }),
    ).findAllByRole("listitem");
    const [counted, ordinary] = await lines;
    expect(counted).toHaveTextContent(
      /^#5 .* Stock count adjustment \u22124 packs .* Stock count$/,
    );
    expect(within(counted!).getByText("Stock count adjustment").tagName).toBe("STRONG");
    expect(ordinary).toHaveTextContent(/^#4 .* Ordinary adjustment \+4 packs .* Found$/);
    expect(listMovements).toHaveBeenLastCalledWith(
      adminScope,
      "prod-1",
      expect.objectContaining({ types: ["adjustment"], page: 1 }),
      expect.anything(),
    );
    // The only mention of failure is the statement that a missing movement does not prove one.
    const mentions = dialog.queryAllByText(/failed|not recorded/i);
    expect(mentions).toHaveLength(1);
    expect(dialog.getByRole("note", { name: "About stock counts" })).toContainElement(mentions[0]!);

    const archive = dialog.getByRole("button", { name: "Archive request and unlock" });
    expect(archive).toBeDisabled();
    await user.click(dialog.getByRole("checkbox", { name: /I have checked the movement history/ }));
    await user.click(archive);
    expect(await screen.findByText(/The refused request was archived/)).toBeInTheDocument();
    expect(readArchive("user-1", "prod-1").map((entry) => entry.record)).toEqual([original]);
    expect(screen.getByRole("button", { name: "Physical stock count" })).toBeEnabled();
    expect(send).toHaveBeenCalledTimes(1);
  });

  it("sends nothing while another tab holds the product's lock", async () => {
    const user = userEvent.setup();
    renderDrawer();
    const form = await openCount(user);
    await user.type(countedField(form), "100");
    await review(user, form);
    const confirm = within(await screen.findByRole("dialog", { name: "Confirm stock count" }));
    const lockName = productLockName("user-1", "shop-1", "prod-1");
    let release: () => void = () => {};
    void locks.request(lockName, () => new Promise<void>((resolve) => (release = resolve)));
    await waitFor(() => expect(locks.isHeld(lockName)).toBe(true));
    await user.click(confirm.getByRole("button", { name: "Record stock count" }));
    expect(
      await confirm.findByText(/being changed in another tab or window right now/),
    ).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
    expect(localStorage.length).toBe(0);
    release();
  });

  it("turns the count off where the browser has no Web Locks", async () => {
    installFakeLocks(null);
    renderDrawer();
    expect(
      await screen.findByText(/Stock changes are turned off in this browser/),
    ).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: "Physical stock count" })).toBeDisabled();
  });
});
