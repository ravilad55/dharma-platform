import {
  act,
  type BoundFunctions,
  fireEvent,
  type queries,
  screen,
  waitFor,
  within,
} from "@testing-library/react";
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
import {
  type PendingOperation,
  pendingStorageKey,
  readArchive,
  readPending,
} from "./pendingOperations";
import { productLockName } from "./productLock";
import { detail, inventoryItem, movement, movementPage, notConfiguredItem } from "./testData";
import { networkFailure, problem, problemWithTrace, timeoutFailure } from "./testErrors";
import type { InventoryItem, StockChangeResult } from "./types";

vi.mock("./api", () => ({
  inventoryApi: { get: vi.fn(), listMovements: vi.fn(), sendStockChange: vi.fn() },
}));
vi.mock("@/features/shops/api", () => ({ shopAdminApi: { get: vi.fn() } }));

const adminScope: ProductScope = { kind: "admin" };
const ownerScope: ProductScope = { kind: "shop", shopId: "shop-1" };
const product = { id: "prod-1", name: "Clay diya", sku: "DIYA-1", shopName: "Lakshmi Stores" };
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;
const send = vi.mocked(inventoryApi.sendStockChange);

function renderDrawer(scope: ProductScope = adminScope) {
  const role = scope.kind === "admin" ? PortalRole.Admin : PortalRole.PoojaShop;
  return renderAsSignedIn(<InventoryDrawer scope={scope} product={product} onClose={vi.fn()} />, [
    role,
  ]);
}

function changeResult(overrides: Partial<StockChangeResult> = {}) {
  return {
    result: {
      productId: "prod-1",
      shopId: "shop-1",
      onHand: 74,
      reserved: 5,
      available: 69,
      updatedAtUtc: "2026-12-18T10:00:01+00:00",
      version: "v2",
      movements: [],
      ...overrides,
    },
    etag: `"${overrides.version ?? "v2"}"`,
  };
}

/**
 * The stock the server reports: `before` until a stock change has been sent, `after` from then on. Every read
 * counts, including the check right before sending, so the forms see what the server would really say.
 */
function stockBeforeAndAfterSend(before: InventoryItem, after: InventoryItem) {
  vi.mocked(inventoryApi.get).mockImplementation(() =>
    Promise.resolve(detail(send.mock.calls.length > 0 ? after : before)),
  );
}

/** Stock without opening stock until one is sent, configured afterwards. */
function givenNotConfiguredThenConfigured() {
  stockBeforeAndAfterSend(
    notConfiguredItem(),
    inventoryItem({ onHand: 0, unit: "pack", version: "v1" }),
  );
}

const lockName = productLockName("user-1", "shop-1", "prod-1");
let locks: FakeLockManager;

/** Another tab of the same user takes the product's lock; returns how to let it go. */
async function anotherTabHoldsTheLock() {
  let release: () => void = () => {};
  void locks.request(lockName, () => new Promise<void>((resolve) => (release = resolve)));
  await waitFor(() => expect(locks.isHeld(lockName)).toBe(true));
  return () => release();
}

type Scope = BoundFunctions<typeof queries>;

const sentKeys = () => send.mock.calls.map((call) => call[4]);

async function openOpeningStock(user: ReturnType<typeof userEvent.setup>) {
  await user.click(await screen.findByRole("button", { name: "Set opening stock" }));
  return within(await screen.findByRole("dialog", { name: "Set opening stock" }));
}

async function openReceipt(user: ReturnType<typeof userEvent.setup>) {
  await user.click(await screen.findByRole("button", { name: "Receive stock" }));
  return within(await screen.findByRole("dialog", { name: "Receive stock" }));
}

async function fillOpeningStock(
  user: ReturnType<typeof userEvent.setup>,
  form: Scope,
  values: { unit?: "Piece" | "Pack"; quantity?: string; threshold?: string; note?: string },
) {
  if (values.unit) await user.click(form.getByRole("radio", { name: values.unit }));
  if (values.quantity !== undefined) {
    await user.type(form.getByRole("textbox", { name: /Opening quantity/ }), values.quantity);
  }
  if (values.threshold !== undefined) {
    await user.type(form.getByRole("textbox", { name: /Low-stock threshold/ }), values.threshold);
  }
  if (values.note !== undefined) {
    await user.type(form.getByRole("textbox", { name: /^Note/ }), values.note);
  }
}

async function review(user: ReturnType<typeof userEvent.setup>, form: Scope) {
  await user.click(form.getByRole("button", { name: "Review" }));
}

beforeEach(() => {
  window.localStorage.clear();
  locks = installFakeLocks()!;
  vi.mocked(inventoryApi.get).mockReset();
  vi.mocked(inventoryApi.listMovements).mockReset().mockResolvedValue(movementPage([]));
  send.mockReset();
  vi.mocked(shopAdminApi.get)
    .mockReset()
    .mockResolvedValue(partnerView({ id: "shop-1", operatedBy: "dharma" }));
});

describe("Opening stock", () => {
  it("is offered only while the product has no opening stock", async () => {
    vi.mocked(inventoryApi.get).mockResolvedValue(detail(inventoryItem()));
    renderDrawer();
    expect(await screen.findByRole("button", { name: "Receive stock" })).toBeEnabled();
    expect(screen.queryByRole("button", { name: "Set opening stock" })).toBeNull();
  });

  it("sets 0 packs when 0 is entered, after a confirmation, and then offers receipts instead", async () => {
    givenNotConfiguredThenConfigured();
    send.mockResolvedValue(changeResult({ onHand: 0, reserved: 0, available: 0, version: "v1" }));
    const user = userEvent.setup();
    renderDrawer();

    expect(await screen.findByRole("button", { name: "Set opening stock" })).toBeEnabled();
    expect(screen.queryByRole("button", { name: "Receive stock" })).toBeNull();
    const form = await openOpeningStock(user);
    expect(form.getByText(/It is set only once and cannot be replaced later/)).toBeInTheDocument();
    // Nothing is preselected.
    expect(form.getByRole("radio", { name: "Piece" })).not.toBeChecked();
    expect(form.getByRole("radio", { name: "Pack" })).not.toBeChecked();
    expect(form.getByRole("textbox", { name: /Opening quantity/ })).toHaveValue("");

    await fillOpeningStock(user, form, { unit: "Pack", quantity: "0" });
    await review(user, form);

    const confirm = within(await screen.findByRole("dialog", { name: "Confirm opening stock" }));
    expect(confirm.getByText("Clay diya")).toBeInTheDocument();
    expect(confirm.getByText("Pack")).toBeInTheDocument();
    expect(confirm.getByText("0 packs")).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
    await user.click(confirm.getByRole("button", { name: "Set opening stock" }));

    expect(await screen.findByText("Opening stock set: 0 packs on hand.")).toBeInTheDocument();
    expect(send).toHaveBeenCalledTimes(1);
    const [scope, productId, operation, payload, key] = send.mock.calls[0]!;
    expect([scope, productId, operation]).toEqual([adminScope, "prod-1", "opening-stock"]);
    expect(payload).toStrictEqual({
      unit: "pack",
      quantity: 0,
      lowStockThreshold: null,
      note: null,
    });
    expect(key).toMatch(uuid);
    // The stock is read again; it is configured now, so opening stock is no longer offered.
    expect(await screen.findByRole("button", { name: "Receive stock" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Set opening stock" })).toBeNull();
    expect(vi.mocked(inventoryApi.get).mock.calls.length).toBeGreaterThanOrEqual(2);
    expect(
      readPending(pendingStorageKey("user-1", adminScope, "prod-1", "opening-stock")),
    ).toBeNull();
  });

  it("lets a shop owner set pieces with a threshold through their own shop's route, note optional", async () => {
    givenNotConfiguredThenConfigured();
    send.mockResolvedValue(changeResult({ onHand: 40, version: "v1" }));
    const user = userEvent.setup();
    renderDrawer(ownerScope);

    const form = await openOpeningStock(user);
    expect(form.getByRole("textbox", { name: "Note (optional)" })).toBeInTheDocument();
    await fillOpeningStock(user, form, { unit: "Piece", quantity: "40", threshold: "5" });
    await review(user, form);
    const confirm = within(await screen.findByRole("dialog", { name: "Confirm opening stock" }));
    expect(confirm.getByText("40 pieces")).toBeInTheDocument();
    expect(confirm.getByText("5 pieces")).toBeInTheDocument();
    await user.click(confirm.getByRole("button", { name: "Set opening stock" }));

    expect(await screen.findByText("Opening stock set: 40 pieces on hand.")).toBeInTheDocument();
    expect(send).toHaveBeenCalledWith(
      ownerScope,
      "prod-1",
      "opening-stock",
      { unit: "piece", quantity: 40, lowStockThreshold: 5, note: null },
      expect.stringMatching(uuid),
    );
    // A shop owner never needs the administrators' shop lookup.
    expect(shopAdminApi.get).not.toHaveBeenCalled();
  });

  it("refuses a missing unit and quantity: missing is not 0", async () => {
    vi.mocked(inventoryApi.get).mockResolvedValue(detail(notConfiguredItem()));
    const user = userEvent.setup();
    renderDrawer();

    const form = await openOpeningStock(user);
    await review(user, form);
    expect(await form.findByText("Choose piece or pack.")).toBeInTheDocument();
    expect(
      form.getByText("Quantity is required. Enter 0 if there is no stock yet."),
    ).toBeInTheDocument();
    expect(screen.queryByRole("dialog", { name: "Confirm opening stock" })).toBeNull();
  });

  it.each([
    ["2.5", "Enter a whole number of pieces or packs."],
    ["-4", "Enter a number from 0 to 1000000."],
    ["1000001", "Enter a number from 0 to 1000000."],
  ])("refuses the quantity %s", async (quantity, message) => {
    vi.mocked(inventoryApi.get).mockResolvedValue(detail(notConfiguredItem()));
    const user = userEvent.setup();
    renderDrawer();

    const form = await openOpeningStock(user);
    await fillOpeningStock(user, form, { unit: "Piece", quantity });
    await review(user, form);
    expect(await form.findByText(message)).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
  });

  it("refuses an invalid low-stock threshold", async () => {
    vi.mocked(inventoryApi.get).mockResolvedValue(detail(notConfiguredItem()));
    const user = userEvent.setup();
    renderDrawer();

    const form = await openOpeningStock(user);
    await fillOpeningStock(user, form, { unit: "Piece", quantity: "3", threshold: "1.5" });
    await review(user, form);
    expect(await form.findByText("Enter a whole number of pieces or packs.")).toBeInTheDocument();
    expect(screen.queryByRole("dialog", { name: "Confirm opening stock" })).toBeNull();
  });

  it("requires an administrator's note in a partner shop and refuses contact details in it", async () => {
    vi.mocked(shopAdminApi.get).mockResolvedValue(partnerView({ id: "shop-1" }));
    vi.mocked(inventoryApi.get).mockResolvedValue(detail(notConfiguredItem()));
    const user = userEvent.setup();
    renderDrawer();

    const form = await openOpeningStock(user);
    expect(
      await form.findByText(
        "This shop is run by a partner. The shop owner will see this change and your note.",
      ),
    ).toBeInTheDocument();
    expect(shopAdminApi.get).toHaveBeenCalledWith("shop-1", expect.anything());
    await fillOpeningStock(user, form, { unit: "Piece", quantity: "3" });
    await review(user, form);
    expect(
      await form.findByText("Explain this change in a note. The shop owner can read it."),
    ).toBeInTheDocument();

    const note = form.getByRole("textbox", { name: /^Note/ });
    await user.type(note, "Owner asked, call 98765 43210");
    await review(user, form);
    expect(
      await form.findByText(/^Leave out phone numbers and email addresses/),
    ).toBeInTheDocument();
    await user.clear(note);
    await user.type(note, "Write to owner@example.in");
    await review(user, form);
    expect(
      await form.findByText(/^Leave out phone numbers and email addresses/),
    ).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
  });
});

describe("Receipt", () => {
  beforeEach(() => {
    stockBeforeAndAfterSend(
      inventoryItem(),
      inventoryItem({ onHand: 74, available: 69, version: "v2" }),
    );
  });

  it("is not offered before opening stock", async () => {
    vi.mocked(inventoryApi.get).mockReset().mockResolvedValue(detail(notConfiguredItem()));
    renderDrawer();
    expect(await screen.findByRole("button", { name: "Set opening stock" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Receive stock" })).toBeNull();
  });

  it.each([
    ["0", "Enter a number from 1 to 1000000."],
    ["1.5", "Enter a whole number of pieces or packs."],
    ["1000001", "Enter a number from 1 to 1000000."],
    ["", "Quantity is required."],
  ])("refuses the quantity %j", async (quantity, message) => {
    const user = userEvent.setup();
    renderDrawer();

    const form = await openReceipt(user);
    if (quantity)
      await user.type(form.getByRole("textbox", { name: /Quantity received/ }), quantity);
    await review(user, form);
    expect(await form.findByText(message)).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
  });

  it("shows the stock on hand apart from the quantity received, and records the receipt", async () => {
    send.mockResolvedValue(changeResult());
    const user = userEvent.setup();
    renderDrawer();
    // The history was open before: it is read again after the receipt.
    await user.click(await screen.findByRole("tab", { name: "Movement history" }));
    await waitFor(() => expect(inventoryApi.listMovements).toHaveBeenCalledTimes(1));
    await user.click(screen.getByRole("tab", { name: "Overview" }));

    const form = await openReceipt(user);
    expect(form.getByText(/Currently on hand:/)).toHaveTextContent("Currently on hand: 62 packs");
    expect(form.getByRole("textbox", { name: "Note (optional)" })).toBeInTheDocument();
    await user.type(form.getByRole("textbox", { name: /Quantity received/ }), "12");
    await user.type(
      form.getByRole("textbox", { name: /Supplier bill number/ }),
      " INV/2026/98765432 ",
    );
    await review(user, form);

    const confirm = within(await screen.findByRole("dialog", { name: "Confirm receipt" }));
    expect(confirm.getByText("+12 packs")).toBeInTheDocument();
    expect(confirm.getByText("62 packs (as last read)")).toBeInTheDocument();
    expect(confirm.getByText("INV/2026/98765432")).toBeInTheDocument();
    await user.click(confirm.getByRole("button", { name: "Record receipt" }));

    expect(
      await screen.findByText("Receipt recorded: +12 packs. On hand is now 74 packs."),
    ).toBeInTheDocument();
    // The bill number goes out exactly as typed; the server trims it.
    expect(send).toHaveBeenCalledWith(
      adminScope,
      "prod-1",
      "receipts",
      { quantity: 12, referenceNumber: " INV/2026/98765432 ", note: null },
      expect.stringMatching(uuid),
    );
    await waitFor(() =>
      expect(screen.getByRole("region", { name: "On hand" })).toHaveTextContent("74packs"),
    );
    await waitFor(() => expect(inventoryApi.listMovements).toHaveBeenCalledTimes(2));
  });

  it("sends an optional note and works through a shop owner's route", async () => {
    send.mockResolvedValue(changeResult());
    const user = userEvent.setup();
    renderDrawer(ownerScope);

    const form = await openReceipt(user);
    await user.type(form.getByRole("textbox", { name: /Quantity received/ }), "3");
    await user.type(form.getByRole("textbox", { name: /^Note/ }), "Second van");
    await review(user, form);
    await user.click(
      within(await screen.findByRole("dialog", { name: "Confirm receipt" })).getByRole("button", {
        name: "Record receipt",
      }),
    );
    await screen.findByText(/^Receipt recorded/);
    expect(send).toHaveBeenCalledWith(
      ownerScope,
      "prod-1",
      "receipts",
      { quantity: 3, referenceNumber: null, note: "Second van" },
      expect.stringMatching(uuid),
    );
  });

  it("requires an administrator's note in a partner shop and refuses an invalid one", async () => {
    vi.mocked(shopAdminApi.get).mockResolvedValue(partnerView({ id: "shop-1" }));
    const user = userEvent.setup();
    renderDrawer();

    const form = await openReceipt(user);
    await form.findByText(/This shop is run by a partner/);
    await user.type(form.getByRole("textbox", { name: /Quantity received/ }), "3");
    await review(user, form);
    expect(
      await form.findByText("Explain this change in a note. The shop owner can read it."),
    ).toBeInTheDocument();
    await user.click(form.getByRole("textbox", { name: /^Note/ }));
    await user.paste("x".repeat(501));
    await review(user, form);
    expect(await form.findByText("Note must be at most 500 characters.")).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
  });
});

describe("Request keys and unresolved requests", () => {
  async function confirmReceipt(user: ReturnType<typeof userEvent.setup>, quantity = "12") {
    const form = await openReceipt(user);
    await user.type(form.getByRole("textbox", { name: /Quantity received/ }), quantity);
    await review(user, form);
    return within(await screen.findByRole("dialog", { name: "Confirm receipt" })).getByRole(
      "button",
      { name: "Record receipt" },
    );
  }

  beforeEach(() => {
    vi.mocked(inventoryApi.get).mockResolvedValue(detail(inventoryItem()));
  });

  it("creates one key for one confirmation, however often it is clicked", async () => {
    let answer: (value: ReturnType<typeof changeResult>) => void = () => {};
    send.mockImplementation(() => new Promise((resolve) => (answer = resolve)));
    const user = userEvent.setup();
    renderDrawer();

    const button = await confirmReceipt(user);
    act(() => {
      fireEvent.click(button);
      fireEvent.click(button);
      fireEvent.click(button);
    });
    expect(button).toBeDisabled();
    // While it waits, the request is stored as being sent and no new one can start. The drawer behind the
    // confirmation is hidden from assistive technology while the dialog is open, hence `hidden`.
    await waitFor(() => expect(send).toHaveBeenCalledTimes(1));
    expect(readPending(pendingStorageKey("user-1", adminScope, "prod-1", "receipts"))?.status).toBe(
      "sending",
    );
    expect(
      await screen.findByRole("status", { name: "Stock change in progress", hidden: true }),
    ).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Receive stock", hidden: true })).toBeDisabled();
    await act(async () => {
      answer(changeResult());
      await Promise.resolve();
    });

    await screen.findByText(/^Receipt recorded/);
    expect(send).toHaveBeenCalledTimes(1);
    // A new logical request gets a new key.
    send.mockResolvedValue(changeResult({ onHand: 80 }));
    await user.click(await confirmReceipt(user, "6"));
    await screen.findByText(/On hand is now 80 packs/);
    expect(send).toHaveBeenCalledTimes(2);
    expect(new Set(sentKeys()).size).toBe(2);
  });

  it.each([
    ["a timeout", timeoutFailure(), /No answer arrived/],
    ["a network failure", networkFailure(), /No answer arrived/],
    ["409 inventory_busy", problem(409, "inventory_busy"), /being changed by someone else/],
    [
      "503 inventory_outcome_unknown",
      problemWithTrace(503, "inventory_outcome_unknown", "00-trace-503"),
      /could not confirm the result/,
    ],
  ])("after %s keeps the request and sends it again unchanged", async (_, failure, reason) => {
    send.mockRejectedValueOnce(failure).mockResolvedValueOnce(changeResult());
    const user = userEvent.setup();
    renderDrawer();

    await user.click(await confirmReceipt(user));
    const notice = await screen.findByRole("alert", { name: "Stock change not confirmed" });
    expect(notice).toHaveTextContent("Not confirmed yet: Receipt of Clay diya");
    expect(notice).toHaveTextContent(reason);
    expect(notice).toHaveTextContent("+12 packs");
    expect(notice).not.toHaveTextContent(/saved\.$|Exception|create a new/i);
    expect(screen.queryByText(/^Receipt recorded/)).toBeNull();
    // The form is locked: the request cannot be changed and sent under the same key.
    expect(screen.getByRole("button", { name: "Receive stock" })).toBeDisabled();

    await user.click(within(notice).getByRole("button", { name: "Send again" }));
    await screen.findByText(/^Receipt recorded/);
    expect(send).toHaveBeenCalledTimes(2);
    expect(send.mock.calls[1]).toEqual(send.mock.calls[0]);
    expect(screen.queryByRole("alert", { name: "Stock change not confirmed" })).toBeNull();
    expect(screen.getByRole("button", { name: "Receive stock" })).toBeEnabled();
  });

  it("shows a 500 as unresolved with its support reference and no server detail", async () => {
    send.mockRejectedValue(problemWithTrace(500, undefined, "00-abc-500"));
    const user = userEvent.setup();
    renderDrawer();

    await user.click(await confirmReceipt(user));
    const notice = await screen.findByRole("alert", { name: "Stock change not confirmed" });
    expect(notice).toHaveTextContent("Support reference: 00-abc-500");
    expect(document.body).not.toHaveTextContent("InvalidOperationException");
  });

  it("keeps an unresolved request across a page reload and sends its stored key", async () => {
    const stored: PendingOperation = {
      version: 1,
      key: "1b4e28ba-2fa1-41d2-883f-0016d3cca427",
      userId: "user-1",
      scope: { kind: "admin" },
      productId: "prod-1",
      productName: "Clay diya",
      unit: "pack",
      // The page was closed while the request was on its way.
      status: "sending",
      createdAtUtc: "2026-12-18T09:00:00.000Z",
      operation: "receipts",
      payload: { quantity: 9, referenceNumber: "B-1", note: null },
    };
    window.localStorage.setItem(
      pendingStorageKey("user-1", adminScope, "prod-1", "receipts"),
      JSON.stringify(stored),
    );
    send.mockResolvedValue(changeResult({ onHand: 71 }));
    const user = userEvent.setup();
    renderDrawer();

    const notice = await screen.findByRole("alert", { name: "Stock change not confirmed" });
    expect(notice).toHaveTextContent("+9 packs");
    expect(notice).toHaveTextContent("B-1");
    expect(await screen.findByRole("button", { name: "Receive stock" })).toBeDisabled();
    await user.click(within(notice).getByRole("button", { name: "Send again" }));

    expect(
      await screen.findByText("Receipt recorded: +9 packs. On hand is now 71 packs."),
    ).toBeInTheDocument();
    expect(send).toHaveBeenCalledWith(adminScope, "prod-1", "receipts", stored.payload, stored.key);
  });

  it("keeps the key when the drawer is closed and opened again", async () => {
    send.mockRejectedValueOnce(networkFailure()).mockResolvedValueOnce(changeResult());
    const user = userEvent.setup();
    const first = renderDrawer();
    await user.click(await confirmReceipt(user));
    await screen.findByRole("alert", { name: "Stock change not confirmed" });
    first.unmount();

    renderDrawer();
    const notice = await screen.findByRole("alert", { name: "Stock change not confirmed" });
    await user.click(within(notice).getByRole("button", { name: "Send again" }));
    await screen.findByText(/^Receipt recorded/);
    expect(send).toHaveBeenCalledTimes(2);
    expect(sentKeys()[1]).toBe(sentKeys()[0]);
  });

  it("settles a request whose drawer was closed before the answer arrived", async () => {
    let answer: (value: ReturnType<typeof changeResult>) => void = () => {};
    send.mockImplementation(() => new Promise((resolve) => (answer = resolve)));
    const user = userEvent.setup();
    const view = renderDrawer();
    await user.click(await confirmReceipt(user));
    await waitFor(() => expect(send).toHaveBeenCalledTimes(1));
    const storageKey = pendingStorageKey("user-1", adminScope, "prod-1", "receipts");
    expect(readPending(storageKey)?.status).toBe("sending");

    view.unmount();
    await act(async () => {
      answer(changeResult());
      await Promise.resolve();
    });
    expect(readPending(storageKey)).toBeNull();
  });

  it("returns to the form after a definitive refusal; the corrected request gets a new key", async () => {
    vi.mocked(shopAdminApi.get).mockResolvedValue(partnerView({ id: "shop-1" }));
    send
      .mockRejectedValueOnce(
        problem(400, "inventory_invalid", {
          quantity: ["Receiving 12 would take the stock above 1000000."],
        }),
      )
      .mockResolvedValueOnce(changeResult());
    const user = userEvent.setup();
    renderDrawer();

    const form = await openReceipt(user);
    await form.findByText(/This shop is run by a partner/);
    await user.type(form.getByRole("textbox", { name: /Quantity received/ }), "12");
    await user.type(form.getByRole("textbox", { name: /^Note/ }), "Late delivery");
    await review(user, form);
    await user.click(
      within(await screen.findByRole("dialog", { name: "Confirm receipt" })).getByRole("button", {
        name: "Record receipt",
      }),
    );

    const again = within(await screen.findByRole("dialog", { name: "Receive stock" }));
    expect(
      await again.findByText("Receiving 12 would take the stock above 1000000."),
    ).toBeInTheDocument();
    expect(
      again.getByText("Please check the highlighted fields and try again."),
    ).toBeInTheDocument();
    // The form keeps what was typed; nothing is pending.
    expect(again.getByRole("textbox", { name: /^Note/ })).toHaveValue("Late delivery");
    expect(readPending(pendingStorageKey("user-1", adminScope, "prod-1", "receipts"))).toBeNull();

    const quantity = again.getByRole("textbox", { name: /Quantity received/ });
    await user.clear(quantity);
    await user.type(quantity, "2");
    await review(user, again);
    await user.click(
      within(await screen.findByRole("dialog", { name: "Confirm receipt" })).getByRole("button", {
        name: "Record receipt",
      }),
    );
    await screen.findByText(/^Receipt recorded/);
    expect(send.mock.calls[1]?.[3]).toEqual({
      quantity: 2,
      referenceNumber: null,
      note: "Late delivery",
    });
    expect(sentKeys()[1]).not.toBe(sentKeys()[0]);
  });

  it("stops on a key conflict, keeps the request locked, and archives it only after a review", async () => {
    send.mockRejectedValue(problemWithTrace(409, "idempotency_conflict", "00-conflict"));
    vi.mocked(inventoryApi.listMovements).mockResolvedValue(
      movementPage([
        movement({ id: "m-7", number: 7, type: "receipt", onHandDelta: 12, onHandAfter: 74 }),
      ]),
    );
    const user = userEvent.setup();
    renderDrawer();

    await user.click(await confirmReceipt(user));
    const notice = await screen.findByRole("alert", { name: "Stock change needs review" });
    // A conflict does not prove that nothing was recorded, and it is never sent again.
    expect(notice).toHaveTextContent(
      "Whether the stock change you confirmed was recorded is not known",
    );
    expect(notice).not.toHaveTextContent(/failed|nothing was changed/i);
    expect(within(notice).queryByRole("button", { name: "Send again" })).toBeNull();
    expect(screen.getByRole("button", { name: "Receive stock" })).toBeDisabled();
    const original = readPending(pendingStorageKey("user-1", adminScope, "prod-1", "receipts"))!;
    expect(original.status).toBe("conflict");

    await user.click(within(notice).getByRole("button", { name: "Review and resolve" }));
    const reviewDialog = within(
      await screen.findByRole("dialog", { name: "Review refused request" }),
    );
    // The original request, as stored, with its key and support reference.
    expect(reviewDialog.getByRole("region", { name: "Original request" })).toHaveTextContent(
      original.key,
    );
    expect(reviewDialog.getByRole("region", { name: "Original request" })).toHaveTextContent(
      "+12 packs",
    );
    expect(reviewDialog.getByText(/00-conflict/)).toBeInTheDocument();
    // The stock and the matching movements are read again.
    expect(await reviewDialog.findByText(/#7 .* Receipt \+12 packs/)).toBeInTheDocument();
    expect(inventoryApi.listMovements).toHaveBeenLastCalledWith(
      adminScope,
      "prod-1",
      expect.objectContaining({ types: ["receipt"], page: 1 }),
      expect.anything(),
    );
    const archive = reviewDialog.getByRole("button", { name: "Archive request and unlock" });
    expect(archive).toBeDisabled();
    // Cancelling keeps everything as it was.
    await user.click(reviewDialog.getByRole("button", { name: "Cancel" }));
    expect(readPending(pendingStorageKey("user-1", adminScope, "prod-1", "receipts"))).toEqual(
      original,
    );

    await user.click(
      within(screen.getByRole("alert", { name: "Stock change needs review" })).getByRole("button", {
        name: "Review and resolve",
      }),
    );
    const again = within(await screen.findByRole("dialog", { name: "Review refused request" }));
    await again.findByText(/#7 /);
    await user.click(again.getByRole("checkbox", { name: /I have checked the movement history/ }));
    await user.click(again.getByRole("button", { name: "Archive request and unlock" }));

    expect(await screen.findByText(/The refused request was archived/)).toBeInTheDocument();
    expect(screen.queryByRole("alert", { name: "Stock change needs review" })).toBeNull();
    expect(readPending(pendingStorageKey("user-1", adminScope, "prod-1", "receipts"))).toBeNull();
    expect(readArchive("user-1", "prod-1").map((entry) => entry.record)).toEqual([original]);
    expect(screen.getByText("Archived requests (1)")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Receive stock" })).toBeEnabled();
    // No new key was made and nothing was sent again.
    expect(send).toHaveBeenCalledTimes(1);
  });

  it("keeps a conflict across a reload until it is reviewed", async () => {
    const stored: PendingOperation = {
      version: 1,
      key: "1b4e28ba-2fa1-41d2-883f-0016d3cca427",
      userId: "user-1",
      scope: { kind: "admin" },
      productId: "prod-1",
      productName: "Clay diya",
      unit: "pack",
      status: "conflict",
      createdAtUtc: "2026-12-18T09:00:00.000Z",
      operation: "receipts",
      payload: { quantity: 9, referenceNumber: "B-1", note: null },
      lastFailure: { status: 409, code: "idempotency_conflict", traceId: "00-x" },
    };
    window.localStorage.setItem(
      pendingStorageKey("user-1", adminScope, "prod-1", "receipts"),
      JSON.stringify(stored),
    );
    renderDrawer();

    const notice = await screen.findByRole("alert", { name: "Stock change needs review" });
    expect(notice).toHaveTextContent("+9 packs");
    expect(await screen.findByRole("button", { name: "Receive stock" })).toBeDisabled();
    expect(send).not.toHaveBeenCalled();
  });

  it("explains and refreshes when opening stock was already set elsewhere", async () => {
    givenNotConfiguredThenConfigured();
    send.mockRejectedValue(problem(409, "inventory_already_configured"));
    const user = userEvent.setup();
    renderDrawer();

    const form = await openOpeningStock(user);
    await fillOpeningStock(user, form, { unit: "Piece", quantity: "5" });
    await review(user, form);
    await user.click(
      within(await screen.findByRole("dialog", { name: "Confirm opening stock" })).getByRole(
        "button",
        { name: "Set opening stock" },
      ),
    );

    expect(
      await screen.findByText(/Opening stock has already been set for this product/),
    ).toBeInTheDocument();
    expect(screen.queryByRole("dialog", { name: "Set opening stock" })).toBeNull();
    expect(await screen.findByRole("button", { name: "Receive stock" })).toBeEnabled();
    expect(
      readPending(pendingStorageKey("user-1", adminScope, "prod-1", "opening-stock")),
    ).toBeNull();
  });

  it("explains that opening stock comes first when a receipt finds none", async () => {
    stockBeforeAndAfterSend(inventoryItem(), notConfiguredItem());
    send.mockRejectedValue(problem(409, "inventory_not_configured"));
    const user = userEvent.setup();
    renderDrawer();

    await user.click(await confirmReceipt(user));
    expect(await screen.findByText(/Set the opening stock first/)).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: "Set opening stock" })).toBeEnabled();
  });

  it.each([
    [problem(403, "forbidden"), "You do not have permission to perform this action."],
    [problem(404, "product_not_found"), "The product was not found. It may have been removed."],
  ])("shows a refusal without keeping the request", async (failure, message) => {
    send.mockRejectedValue(failure);
    const user = userEvent.setup();
    renderDrawer(ownerScope);

    await user.click(await confirmReceipt(user));
    const form = within(await screen.findByRole("dialog", { name: "Receive stock" }));
    expect(await form.findByText(message)).toBeInTheDocument();
    expect(readPending(pendingStorageKey("user-1", ownerScope, "prod-1", "receipts"))).toBeNull();
  });
});

describe("Other tabs and old forms", () => {
  beforeEach(() => {
    vi.mocked(inventoryApi.get).mockResolvedValue(detail(inventoryItem()));
  });

  async function confirmReceipt(user: ReturnType<typeof userEvent.setup>, quantity = "12") {
    const form = await openReceipt(user);
    await user.type(form.getByRole("textbox", { name: /Quantity received/ }), quantity);
    await review(user, form);
    return within(await screen.findByRole("dialog", { name: "Confirm receipt" }));
  }

  it("sends nothing while another tab holds the product's lock, and says so", async () => {
    const user = userEvent.setup();
    renderDrawer();
    const confirm = await confirmReceipt(user);
    const release = await anotherTabHoldsTheLock();

    await user.click(confirm.getByRole("button", { name: "Record receipt" }));
    expect(
      await confirm.findByText(/being changed in another tab or window right now/),
    ).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
    expect(localStorage.length).toBe(0);

    release();
    await waitFor(() => expect(locks.isHeld(lockName)).toBe(false));
    send.mockResolvedValue(changeResult());
    await user.click(confirm.getByRole("button", { name: "Record receipt" }));
    await screen.findByText(/^Receipt recorded/);
    expect(send).toHaveBeenCalledTimes(1);
  });

  it("shows another tab's request as handled there, then offers to send it again once that tab is gone", async () => {
    const stored: PendingOperation = {
      version: 1,
      key: "1b4e28ba-2fa1-41d2-883f-0016d3cca427",
      userId: "user-1",
      scope: { kind: "admin" },
      productId: "prod-1",
      productName: "Clay diya",
      unit: "pack",
      status: "sending",
      createdAtUtc: "2026-12-18T09:00:00.000Z",
      operation: "receipts",
      payload: { quantity: 9, referenceNumber: null, note: null },
    };
    window.localStorage.setItem(
      pendingStorageKey("user-1", adminScope, "prod-1", "receipts"),
      JSON.stringify(stored),
    );
    const release = await anotherTabHoldsTheLock();
    send.mockResolvedValue(changeResult({ onHand: 71 }));
    const user = userEvent.setup();
    renderDrawer();

    const elsewhere = await screen.findByRole("status", { name: "Stock change in another tab" });
    expect(elsewhere).toHaveTextContent("Being handled in another tab: Receipt of Clay diya");
    expect(within(elsewhere).queryByRole("button")).toBeNull();
    expect(await screen.findByRole("button", { name: "Receive stock" })).toBeDisabled();

    // The other tab is closed: the browser releases its lock without anything being written.
    release();
    const notice = await screen.findByRole("alert", { name: "Stock change not confirmed" });
    await user.click(within(notice).getByRole("button", { name: "Send again" }));
    await screen.findByText(/^Receipt recorded: \+9 packs/);
    expect(send).toHaveBeenCalledWith(adminScope, "prod-1", "receipts", stored.payload, stored.key);
  });

  it("re-checks the stock before sending and asks again when it changed, without making a key", async () => {
    let current = inventoryItem();
    vi.mocked(inventoryApi.get).mockImplementation(() => Promise.resolve(detail(current)));
    send.mockResolvedValue(changeResult({ onHand: 86, version: "v3" }));
    const user = userEvent.setup();
    renderDrawer();
    const confirm = await confirmReceipt(user);
    expect(confirm.getByText("62 packs (as last read)")).toBeInTheDocument();

    // Another tab recorded a receipt meanwhile.
    current = inventoryItem({ onHand: 74, available: 69, version: "v2" });
    await user.click(confirm.getByRole("button", { name: "Record receipt" }));

    expect(await confirm.findByText(/changed since you opened this form/)).toBeInTheDocument();
    expect(confirm.getByText("74 packs (as last read)")).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
    expect(localStorage.length).toBe(0);

    await user.click(confirm.getByRole("button", { name: "Record receipt" }));
    await screen.findByText(/^Receipt recorded/);
    expect(send).toHaveBeenCalledTimes(1);
    expect(sentKeys()).toEqual([expect.stringMatching(uuid)]);
  });

  it("closes an opening-stock form that another tab made obsolete, and sends nothing", async () => {
    let current = notConfiguredItem();
    vi.mocked(inventoryApi.get).mockImplementation(() => Promise.resolve(detail(current)));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openOpeningStock(user);
    await fillOpeningStock(user, form, { unit: "Pack", quantity: "5" });
    await review(user, form);

    current = inventoryItem({ version: "v1" });
    await user.click(
      within(await screen.findByRole("dialog", { name: "Confirm opening stock" })).getByRole(
        "button",
        { name: "Set opening stock" },
      ),
    );
    expect(await screen.findByText(/Opening stock was set in the meantime/)).toBeInTheDocument();
    expect(screen.queryByRole("dialog", { name: "Confirm opening stock" })).toBeNull();
    expect(send).not.toHaveBeenCalled();
  });

  it("turns stock changes off where the browser has no Web Locks", async () => {
    installFakeLocks(null);
    renderDrawer();

    expect(
      await screen.findByText(/Stock changes are turned off in this browser/),
    ).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: "Receive stock" })).toBeDisabled();
  });

  it("reads the stock again when another tab settles the product's request", async () => {
    const slot = pendingStorageKey("user-1", adminScope, "prod-1", "receipts");
    const stored: PendingOperation = {
      version: 1,
      key: "1b4e28ba-2fa1-41d2-883f-0016d3cca427",
      userId: "user-1",
      scope: { kind: "admin" },
      productId: "prod-1",
      productName: "Clay diya",
      unit: "pack",
      status: "uncertain",
      createdAtUtc: "2026-12-18T09:00:00.000Z",
      operation: "receipts",
      payload: { quantity: 9, referenceNumber: null, note: null },
    };
    window.localStorage.setItem(slot, JSON.stringify(stored));
    renderDrawer();
    await screen.findByRole("alert", { name: "Stock change not confirmed" });
    const reads = vi.mocked(inventoryApi.get).mock.calls.length;

    // The other tab got its answer and removed the record; this tab hears of it through the storage event.
    window.localStorage.removeItem(slot);
    act(() => {
      window.dispatchEvent(new StorageEvent("storage", { key: slot }));
    });
    await waitFor(() =>
      expect(screen.queryByRole("alert", { name: "Stock change not confirmed" })).toBeNull(),
    );
    await waitFor(() =>
      expect(vi.mocked(inventoryApi.get).mock.calls.length).toBeGreaterThan(reads),
    );
    expect(screen.getByRole("button", { name: "Receive stock" })).toBeEnabled();
  });
});
