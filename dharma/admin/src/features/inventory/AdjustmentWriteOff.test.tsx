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
import type { InventoryItem, RecordedMovement, StockChangeResult } from "./types";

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

/** 100 packs on hand, 20 of them reserved for orders, 80 available. */
const stock = inventoryItem({ onHand: 100, reserved: 20, available: 80, version: "v1" });

function renderDrawer(scope: ProductScope = adminScope) {
  const role = scope.kind === "admin" ? PortalRole.Admin : PortalRole.PoojaShop;
  return renderAsSignedIn(<InventoryDrawer scope={scope} product={product} onClose={vi.fn()} />, [
    role,
  ]);
}

function recorded(overrides: Partial<RecordedMovement>): RecordedMovement {
  return {
    id: "mov-9",
    number: 9,
    type: "adjustment",
    reason: "found",
    onHandBefore: 100,
    onHandDelta: 5,
    onHandAfter: 105,
    reservedDelta: 0,
    reservedAfter: 20,
    referenceNumber: null,
    note: null,
    actor: "admin",
    ...overrides,
  };
}

function answer(onHand: number, movementOverrides: Partial<RecordedMovement>) {
  const result: StockChangeResult = {
    productId: "prod-1",
    shopId: "shop-1",
    onHand,
    reserved: 20,
    available: onHand - 20,
    updatedAtUtc: "2026-12-18T10:00:01+00:00",
    version: "v2",
    movements: [recorded({ onHandAfter: onHand, ...movementOverrides })],
  };
  return { result, etag: '"v2"' };
}

/** The server's stock: `before` until something was sent, `after` from then on. */
function stockBeforeAndAfterSend(before: InventoryItem, after: InventoryItem) {
  get.mockImplementation(() =>
    Promise.resolve(detail(send.mock.calls.length > 0 ? after : before)),
  );
}

async function openAdjustment(user: User) {
  await user.click(await screen.findByRole("button", { name: "Adjust stock" }));
  return within(await screen.findByRole("dialog", { name: "Adjust stock" }));
}

async function openWriteOff(user: User) {
  await user.click(await screen.findByRole("button", { name: "Write off stock" }));
  return within(await screen.findByRole("dialog", { name: "Write off stock" }));
}

const changeField = (form: Scope) => form.getByRole("textbox", { name: /^Adjustment \(packs\)/ });
const quantityField = (form: Scope) =>
  form.getByRole("textbox", { name: /^Quantity to remove \(packs\)/ });
const noteField = (form: Scope) => form.getByRole("textbox", { name: /^Note/ });
const radioNames = (form: Scope, group: string) =>
  within(form.getByRole("radiogroup", { name: group }))
    .getAllByRole("radio")
    .map((radio) => radio.getAttribute("value"));

async function review(user: User, form: Scope) {
  await user.click(form.getByRole("button", { name: "Review" }));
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

describe("Stock adjustment", () => {
  it("is not offered before opening stock, like write-offs", async () => {
    get.mockResolvedValue(detail(notConfiguredItem()));
    renderDrawer();
    expect(await screen.findByRole("button", { name: "Set opening stock" })).toBeEnabled();
    expect(screen.queryByRole("button", { name: "Adjust stock" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Write off stock" })).toBeNull();
  });

  it("records a positive adjustment after a confirmation, then reads the stock and history again", async () => {
    stockBeforeAndAfterSend(
      stock,
      inventoryItem({ onHand: 105, reserved: 20, available: 85, version: "v2" }),
    );
    send.mockResolvedValue(answer(105, { onHandDelta: 5, reason: "found" }));
    const user = userEvent.setup();
    renderDrawer();
    // The history is open in the drawer, so it must be read again after the change.
    await user.click(await screen.findByRole("tab", { name: "Movement history" }));
    await waitFor(() => expect(listMovements).toHaveBeenCalled());
    await user.click(screen.getByRole("tab", { name: "Overview" }));
    const historyReads = listMovements.mock.calls.length;

    const form = await openAdjustment(user);
    // The stock as last read, on hand apart from reserved and available.
    const figures = form.getByRole("note", { name: "Current stock" });
    expect(within(figures).getByText("On hand").nextSibling).toHaveTextContent("100 packs");
    expect(within(figures).getByText("Reserved for orders").nextSibling).toHaveTextContent(
      "20 packs",
    );
    expect(within(figures).getByText("Available").nextSibling).toHaveTextContent("80 packs");
    expect(form.getByRole("status", { name: "Adjustment preview" })).toHaveTextContent(
      "enter the adjustment first",
    );

    await user.type(changeField(form), "+5");
    expect(form.getByRole("status", { name: "Adjustment preview" })).toHaveTextContent(
      "Direction: Increase. Adds 5 packs. Estimated on hand afterwards: 105 packs (an estimate",
    );
    expect(radioNames(form, "Reason for the increase")).toEqual(["found", "entry_error", "other"]);
    await user.click(form.getByRole("radio", { name: /^Found/ }));
    await review(user, form);

    const confirm = within(await screen.findByRole("dialog", { name: "Confirm adjustment" }));
    expect(confirm.getByText("+5 packs (adds 5 packs)")).toBeInTheDocument();
    expect(confirm.getByText("Found")).toBeInTheDocument();
    expect(confirm.getByText("100 → 105 packs (estimate)")).toBeInTheDocument();
    expect(confirm.getByText("20 packs (not changed)")).toBeInTheDocument();
    expect(confirm.getByText("80 → 85 packs (estimate)")).toBeInTheDocument();
    expect(confirm.getByText(/nothing has been changed yet/)).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
    expect(localStorage.length).toBe(0);
    await user.click(confirm.getByRole("button", { name: "Record adjustment" }));

    expect(
      await screen.findByText(
        "Adjustment recorded: +5 packs (Found). On hand is now 105 packs, 85 available.",
      ),
    ).toBeInTheDocument();
    expect(send).toHaveBeenCalledTimes(1);
    const [scope, productId, operation, payload, key] = send.mock.calls[0]!;
    expect([scope, productId, operation]).toEqual([adminScope, "prod-1", "adjustments"]);
    expect(payload).toStrictEqual({ quantityChange: 5, reason: "found", note: null });
    expect(key).toMatch(uuid);
    await waitFor(() => expect(listMovements.mock.calls.length).toBeGreaterThan(historyReads));
    // Read before the form, right before sending, and after the confirmed change.
    await waitFor(() => expect(get.mock.calls.length).toBeGreaterThanOrEqual(3));
    expect(
      readPending(pendingStorageKey("user-1", adminScope, "prod-1", "adjustments")),
    ).toBeNull();
  });

  it("records a negative adjustment through a shop owner's own route", async () => {
    send.mockResolvedValue(answer(97, { onHandDelta: -3, reason: "lost" }));
    const user = userEvent.setup();
    renderDrawer(ownerScope);

    const form = await openAdjustment(user);
    await user.type(changeField(form), "-3");
    expect(form.getByRole("status", { name: "Adjustment preview" })).toHaveTextContent(
      "Direction: Decrease. Removes 3 packs. Estimated on hand afterwards: 97 packs",
    );
    expect(radioNames(form, "Reason for the decrease")).toEqual([
      "lost",
      "returned_to_supplier",
      "entry_error",
      "other",
    ]);
    // A shop owner's note is optional for lost.
    expect(noteField(form)).not.toBeRequired();
    await user.click(form.getByRole("radio", { name: /^Lost/ }));
    await review(user, form);

    const confirm = within(await screen.findByRole("dialog", { name: "Confirm adjustment" }));
    expect(confirm.getByText("\u22123 packs (removes 3 packs)")).toBeInTheDocument();
    expect(confirm.getByText("100 → 97 packs (estimate)")).toBeInTheDocument();
    await user.click(confirm.getByRole("button", { name: "Record adjustment" }));

    expect(
      await screen.findByText(/^Adjustment recorded: \u22123 packs \(Lost\)/),
    ).toBeInTheDocument();
    expect(send).toHaveBeenCalledWith(
      ownerScope,
      "prod-1",
      "adjustments",
      { quantityChange: -3, reason: "lost", note: null },
      expect.stringMatching(uuid),
    );
    expect(shopAdminApi.get).not.toHaveBeenCalled();
  });

  it.each([
    ["zero", "0", "Enter a number from -1000000 to 1000000, but not 0."],
    ["negative zero", "-0", "Enter a number from -1000000 to 1000000, but not 0."],
    ["a fraction", "2.5", /^Enter a whole number: 5 adds 5 units/],
    ["a negative fraction", "-0.5", /^Enter a whole number: 5 adds 5 units/],
    ["a quoted numeric string", '"5"', /^Enter a whole number: 5 adds 5 units/],
    ["an exponent", "1e3", /^Enter a whole number: 5 adds 5 units/],
    ["letters", "5 packs", /^Enter a whole number: 5 adds 5 units/],
    ["more than 1,000,000", "1000001", "Enter a number from -1000000 to 1000000, but not 0."],
    ["less than -1,000,000", "-1000001", "Enter a number from -1000000 to 1000000, but not 0."],
    ["nothing", "", "Quantity change is required."],
  ])("refuses %s without sending anything", async (_, typed, message) => {
    const user = userEvent.setup();
    renderDrawer();
    const form = await openAdjustment(user);
    if (typed !== "") await user.type(changeField(form), typed);
    await review(user, form);

    expect(await form.findByText(message)).toBeInTheDocument();
    expect(changeField(form)).toHaveAttribute("aria-invalid", "true");
    expect(screen.queryByRole("dialog", { name: "Confirm adjustment" })).toBeNull();
    // No reason can be chosen without a valid direction.
    expect(form.queryByRole("radiogroup")).toBeNull();
    expect(send).not.toHaveBeenCalled();
  });

  it("changes the reasons with the direction and clears a reason that no longer fits", async () => {
    const user = userEvent.setup();
    renderDrawer();
    const form = await openAdjustment(user);

    await user.type(changeField(form), "5");
    await user.click(form.getByRole("radio", { name: /^Found/ }));
    expect(form.getByRole("radio", { name: /^Found/ })).toBeChecked();
    await user.clear(changeField(form));
    await user.type(changeField(form), "-5");

    expect(radioNames(form, "Reason for the decrease")).not.toContain("found");
    expect(within(form.getByRole("radiogroup")).queryByRole("radio", { checked: true })).toBeNull();
    // stock_count is never offered: only a stock count records it.
    expect(form.queryByRole("radio", { name: /Stock count/ })).toBeNull();
    await review(user, form);
    expect(await form.findByText("Choose a reason.")).toBeInTheDocument();

    // A reason valid in both directions is kept.
    await user.click(form.getByRole("radio", { name: /^Entry error/ }));
    await user.clear(changeField(form));
    await user.type(changeField(form), "4");
    expect(form.getByRole("radio", { name: /^Entry error/ })).toBeChecked();
  });

  it.each([
    ["Other", /^Other/],
    ["Entry error", /^Entry error/],
  ])("requires a note for %s", async (label, radio) => {
    send.mockResolvedValue(answer(98, { onHandDelta: -2, reason: "other" }));
    const user = userEvent.setup();
    renderDrawer(ownerScope);
    const form = await openAdjustment(user);
    await user.type(changeField(form), "-2");
    await user.click(form.getByRole("radio", { name: radio }));
    expect(noteField(form)).toBeRequired();
    await review(user, form);

    expect(
      await form.findByText(`Explain this change in a note: the reason "${label}" needs one.`),
    ).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
    await user.type(noteField(form), "Shelf recount after delivery mix-up");
    await review(user, form);
    expect(await screen.findByRole("dialog", { name: "Confirm adjustment" })).toBeInTheDocument();
  });

  it("requires an administrator's note in a partner shop and refuses contact details in it", async () => {
    vi.mocked(shopAdminApi.get).mockResolvedValue(
      partnerView({ id: "shop-1", operatedBy: "partner" }),
    );
    const user = userEvent.setup();
    renderDrawer();
    const form = await openAdjustment(user);
    expect(await form.findByText(/This shop is run by a partner/)).toBeInTheDocument();
    await user.type(changeField(form), "5");
    await user.click(form.getByRole("radio", { name: /^Found/ }));
    await review(user, form);
    expect(
      await form.findByText("Explain this change in a note. The shop owner can read it."),
    ).toBeInTheDocument();

    await user.type(noteField(form), "Call me on 98765 43210");
    await review(user, form);
    expect(
      await form.findByText(/^Leave out phone numbers and email addresses/),
    ).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
  });

  it("refuses to remove reserved units before anything is sent", async () => {
    const user = userEvent.setup();
    renderDrawer();
    const form = await openAdjustment(user);
    await user.type(changeField(form), "-81");
    expect(form.getByRole("status", { name: "Adjustment preview" })).toHaveTextContent(
      "At most 80 packs can be removed: 100 are on hand, and 20 of them are reserved for orders.",
    );
    await user.click(form.getByRole("radio", { name: /^Lost/ }));
    await review(user, form);

    expect(changeField(form)).toHaveAccessibleDescription(
      "At most 80 packs can be removed: 100 are on hand, and 20 of them are reserved for orders.",
    );
    expect(screen.queryByRole("dialog", { name: "Confirm adjustment" })).toBeNull();
    expect(send).not.toHaveBeenCalled();
  });

  it("shows the server's reserved-stock refusal, keeps nothing and reads the stock again", async () => {
    stockBeforeAndAfterSend(stock, inventoryItem({ onHand: 100, reserved: 98, available: 2 }));
    send.mockRejectedValue(problem(409, "quantity_exceeds_stock"));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openAdjustment(user);
    await user.type(changeField(form), "-3");
    await user.click(form.getByRole("radio", { name: /^Lost/ }));
    await review(user, form);
    await user.click(
      within(await screen.findByRole("dialog", { name: "Confirm adjustment" })).getByRole(
        "button",
        { name: "Record adjustment" },
      ),
    );

    const again = within(await screen.findByRole("dialog", { name: "Adjust stock" }));
    expect(
      await again.findByText(/Units reserved for orders cannot be removed/, { selector: "div" }),
    ).toBeInTheDocument();
    expect(again.queryByText(/changed by someone else/)).toBeNull();
    expect(changeField(again)).toHaveAccessibleDescription(
      "More than the available stock: reserved units cannot be removed.",
    );
    // The figures in the form are the ones read again after the refusal.
    await waitFor(() =>
      expect(
        within(again.getByRole("note", { name: "Current stock" })).getByText("Available")
          .nextSibling,
      ).toHaveTextContent("2 packs"),
    );
    expect(
      readPending(pendingStorageKey("user-1", adminScope, "prod-1", "adjustments")),
    ).toBeNull();
  });

  it("explains that opening stock comes first when the product has none any more", async () => {
    stockBeforeAndAfterSend(stock, notConfiguredItem());
    send.mockRejectedValue(problem(409, "inventory_not_configured"));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openAdjustment(user);
    await user.type(changeField(form), "5");
    await user.click(form.getByRole("radio", { name: /^Found/ }));
    await review(user, form);
    await user.click(
      within(await screen.findByRole("dialog", { name: "Confirm adjustment" })).getByRole(
        "button",
        { name: "Record adjustment" },
      ),
    );

    expect(await screen.findByText(/Set the opening stock first/)).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: "Set opening stock" })).toBeEnabled();
    expect(screen.queryByRole("button", { name: "Adjust stock" })).toBeNull();
  });

  it("goes back to the form from the confirmation without sending", async () => {
    const user = userEvent.setup();
    renderDrawer();
    const form = await openAdjustment(user);
    await user.type(changeField(form), "5");
    await user.click(form.getByRole("radio", { name: /^Found/ }));
    await review(user, form);
    await user.click(
      within(await screen.findByRole("dialog", { name: "Confirm adjustment" })).getByRole(
        "button",
        { name: "Back" },
      ),
    );
    expect(
      changeField(within(await screen.findByRole("dialog", { name: "Adjust stock" }))),
    ).toHaveValue("5");
    expect(send).not.toHaveBeenCalled();
  });
});

describe("Stock write-off", () => {
  async function fill(
    user: User,
    form: Scope,
    values: { type?: "Damage" | "Wastage"; reason?: string; quantity?: string; note?: string },
  ) {
    if (values.type)
      await user.click(form.getByRole("radio", { name: new RegExp(`^${values.type}`) }));
    if (values.reason) await user.click(form.getByRole("radio", { name: values.reason }));
    if (values.quantity !== undefined) await user.type(quantityField(form), values.quantity);
    if (values.note !== undefined) await user.type(noteField(form), values.note);
  }

  it("offers only the damage reasons for damage, and only the wastage reasons for wastage", async () => {
    const user = userEvent.setup();
    renderDrawer();
    const form = await openWriteOff(user);
    expect(form.getByText(/choose damage or wastage first/)).toBeInTheDocument();
    expect(form.getByRole("radio", { name: /^Damage/ })).not.toBeChecked();
    expect(form.getByRole("radio", { name: /^Wastage/ })).not.toBeChecked();

    await fill(user, form, { type: "Damage" });
    expect(radioNames(form, "Reason for the damage")).toEqual([
      "damaged",
      "broken",
      "contaminated",
    ]);
    await fill(user, form, { reason: "Broken" });
    await fill(user, form, { type: "Wastage" });
    expect(radioNames(form, "Reason for the wastage")).toEqual([
      "wilted",
      "spoiled",
      "unsold_discarded",
    ]);
    // The damage reason was cleared, not carried over.
    expect(
      within(form.getByRole("radiogroup", { name: "Reason for the wastage" })).queryByRole(
        "radio",
        { checked: true },
      ),
    ).toBeNull();
    expect(form.queryByRole("radio", { name: /expir/i })).toBeNull();
    await fill(user, form, { quantity: "2" });
    await review(user, form);
    expect(await form.findByText("Choose a reason.")).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
  });

  it("records damage after a confirmation and reads the stock and history again", async () => {
    stockBeforeAndAfterSend(
      stock,
      inventoryItem({ onHand: 95, reserved: 20, available: 75, version: "v2" }),
    );
    send.mockResolvedValue(answer(95, { type: "damage", reason: "broken", onHandDelta: -5 }));
    const user = userEvent.setup();
    renderDrawer();
    await user.click(await screen.findByRole("tab", { name: "Movement history" }));
    await waitFor(() => expect(listMovements).toHaveBeenCalled());
    await user.click(screen.getByRole("tab", { name: "Overview" }));
    const historyReads = listMovements.mock.calls.length;

    const form = await openWriteOff(user);
    await fill(user, form, { type: "Damage", reason: "Broken", quantity: "5" });
    expect(form.getByRole("status", { name: "Write-off preview" })).toHaveTextContent(
      "Removes 5 packs. Estimated on hand afterwards: 95 packs",
    );
    await review(user, form);

    const confirm = within(await screen.findByRole("dialog", { name: "Confirm write-off" }));
    expect(confirm.getByText("Damage")).toBeInTheDocument();
    expect(confirm.getByText("Broken")).toBeInTheDocument();
    expect(confirm.getByText("\u22125 packs (removes 5 packs)")).toBeInTheDocument();
    expect(confirm.getByText("100 → 95 packs (estimate)")).toBeInTheDocument();
    expect(confirm.getByText("20 packs (not changed)")).toBeInTheDocument();
    expect(confirm.getByText("80 → 75 packs (estimate)")).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
    await user.click(confirm.getByRole("button", { name: "Record write-off" }));

    expect(
      await screen.findByText(
        "Damage recorded: 5 packs written off (Broken). On hand is now 95 packs, 75 available.",
      ),
    ).toBeInTheDocument();
    expect(send).toHaveBeenCalledWith(
      adminScope,
      "prod-1",
      "write-offs",
      { type: "damage", quantity: 5, reason: "broken", note: null },
      expect.stringMatching(uuid),
    );
    await waitFor(() => expect(listMovements.mock.calls.length).toBeGreaterThan(historyReads));
    expect(get.mock.calls.length).toBeGreaterThanOrEqual(3);
  });

  it("records wastage as wastage through a shop owner's route", async () => {
    send.mockResolvedValue(
      answer(96, { type: "wastage", reason: "unsold_discarded", onHandDelta: -4 }),
    );
    const user = userEvent.setup();
    renderDrawer(ownerScope);
    const form = await openWriteOff(user);
    await fill(user, form, { type: "Wastage", reason: "Unsold, discarded", quantity: "4" });
    await review(user, form);
    await user.click(
      within(await screen.findByRole("dialog", { name: "Confirm write-off" })).getByRole("button", {
        name: "Record write-off",
      }),
    );
    expect(
      await screen.findByText(/^Wastage recorded: 4 packs written off \(Unsold, discarded\)/),
    ).toBeInTheDocument();
    expect(send.mock.calls[0]!.slice(0, 4)).toEqual([
      ownerScope,
      "prod-1",
      "write-offs",
      { type: "wastage", quantity: 4, reason: "unsold_discarded", note: null },
    ]);
  });

  it("lets the entire unreserved quantity be written off", async () => {
    send.mockResolvedValue(answer(20, { type: "damage", reason: "damaged", onHandDelta: -80 }));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openWriteOff(user);
    await fill(user, form, { type: "Damage", reason: "Damaged", quantity: "80" });
    await review(user, form);
    const confirm = within(await screen.findByRole("dialog", { name: "Confirm write-off" }));
    expect(confirm.getByText("100 → 20 packs (estimate)")).toBeInTheDocument();
    expect(confirm.getByText("80 → 0 packs (estimate)")).toBeInTheDocument();
    await user.click(confirm.getByRole("button", { name: "Record write-off" }));
    expect(await screen.findByText(/^Damage recorded: 80 packs written off/)).toBeInTheDocument();
  });

  it("refuses more than the available quantity before sending", async () => {
    const user = userEvent.setup();
    renderDrawer();
    const form = await openWriteOff(user);
    await fill(user, form, { type: "Damage", reason: "Damaged", quantity: "81" });
    expect(form.getByRole("status", { name: "Write-off preview" })).toHaveTextContent(
      "At most 80 packs can be removed",
    );
    await review(user, form);
    expect(quantityField(form)).toHaveAccessibleDescription(
      "At most 80 packs can be removed: 100 are on hand, and 20 of them are reserved for orders.",
    );
    expect(send).not.toHaveBeenCalled();
  });

  it("shows the server's refusal when more than the available stock is written off", async () => {
    send.mockRejectedValue(problem(409, "quantity_exceeds_stock"));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openWriteOff(user);
    await fill(user, form, { type: "Wastage", reason: "Spoiled", quantity: "10" });
    await review(user, form);
    await user.click(
      within(await screen.findByRole("dialog", { name: "Confirm write-off" })).getByRole("button", {
        name: "Record write-off",
      }),
    );
    const again = within(await screen.findByRole("dialog", { name: "Write off stock" }));
    expect(
      await again.findByText(/Not enough stock for this change, so nothing was changed/),
    ).toBeInTheDocument();
    expect(quantityField(again)).toHaveAccessibleDescription(
      "More than the available stock: reserved units cannot be written off.",
    );
    expect(readPending(pendingStorageKey("user-1", adminScope, "prod-1", "write-offs"))).toBeNull();
  });

  it.each([
    ["zero", "0", "Enter a number from 1 to 1000000."],
    ["a negative number", "-5", "Enter a number from 1 to 1000000."],
    ["more than 1,000,000", "1000001", "Enter a number from 1 to 1000000."],
    ["a fraction", "2.5", "Enter a whole number of pieces or packs."],
    ["a quoted numeric string", '"5"', "Enter a whole number of pieces or packs."],
    ["an exponent", "1e1", "Enter a whole number of pieces or packs."],
    ["nothing", "", "Quantity is required."],
  ])("refuses %s as the quantity", async (_, typed, message) => {
    const user = userEvent.setup();
    renderDrawer();
    const form = await openWriteOff(user);
    await fill(user, form, { type: "Damage", reason: "Damaged" });
    if (typed !== "") await user.type(quantityField(form), typed);
    await review(user, form);
    expect(await form.findByText(message)).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
  });

  it("requires an administrator's note in a partner shop and refuses an invalid one", async () => {
    vi.mocked(shopAdminApi.get).mockResolvedValue(
      partnerView({ id: "shop-1", operatedBy: "partner" }),
    );
    const user = userEvent.setup();
    renderDrawer();
    const form = await openWriteOff(user);
    expect(await form.findByText(/This shop is run by a partner/)).toBeInTheDocument();
    await fill(user, form, { type: "Damage", reason: "Contaminated", quantity: "2" });
    await review(user, form);
    expect(
      await form.findByText("Explain this change in a note. The shop owner can read it."),
    ).toBeInTheDocument();
    await user.type(noteField(form), "write to owner@example.com");
    await review(user, form);
    expect(
      await form.findByText(/^Leave out phone numbers and email addresses/),
    ).toBeInTheDocument();
    await user.clear(noteField(form));
    await user.type(noteField(form), "Rain leak in the store room");
    await review(user, form);
    expect(await screen.findByRole("dialog", { name: "Confirm write-off" })).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
  });
});

describe("Adjustments and write-offs share the product's request lifecycle", () => {
  it("locks every stock action while an adjustment is unresolved, and sends it again unchanged", async () => {
    send
      .mockRejectedValueOnce(problemWithTrace(503, "inventory_outcome_unknown", "00-adj-503"))
      .mockResolvedValueOnce(answer(97, { onHandDelta: -3, reason: "lost" }));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openAdjustment(user);
    await user.type(changeField(form), "-3");
    await user.click(form.getByRole("radio", { name: /^Lost/ }));
    await review(user, form);
    await user.click(
      within(await screen.findByRole("dialog", { name: "Confirm adjustment" })).getByRole(
        "button",
        { name: "Record adjustment" },
      ),
    );

    const notice = await screen.findByRole("alert", { name: "Stock change not confirmed" });
    expect(notice).toHaveTextContent("Not confirmed yet: Adjustment of Clay diya");
    expect(notice).toHaveTextContent("\u22123 packs");
    expect(notice).toHaveTextContent("Lost");
    expect(notice).toHaveTextContent("Support reference: 00-adj-503");
    expect(notice).not.toHaveTextContent(/new key|Exception/i);
    for (const name of ["Receive stock", "Adjust stock", "Write off stock"]) {
      expect(screen.getByRole("button", { name })).toBeDisabled();
    }

    await user.click(within(notice).getByRole("button", { name: "Send again" }));
    await screen.findByText(/^Adjustment recorded/);
    expect(send).toHaveBeenCalledTimes(2);
    expect(send.mock.calls[1]).toEqual(send.mock.calls[0]);
    expect(screen.getByRole("button", { name: "Write off stock" })).toBeEnabled();
  });

  it("keeps a write-off after a network failure across a reload, with its key and body", async () => {
    send.mockRejectedValueOnce(networkFailure());
    const user = userEvent.setup();
    const first = renderDrawer();
    const form = await openWriteOff(user);
    await user.click(form.getByRole("radio", { name: /^Wastage/ }));
    await user.click(form.getByRole("radio", { name: "Wilted" }));
    await user.type(quantityField(form), "6");
    await review(user, form);
    await user.click(
      within(await screen.findByRole("dialog", { name: "Confirm write-off" })).getByRole("button", {
        name: "Record write-off",
      }),
    );
    await screen.findByRole("alert", { name: "Stock change not confirmed" });
    const kept = readPending(pendingStorageKey("user-1", adminScope, "prod-1", "write-offs"))!;
    expect(kept.payload).toStrictEqual({
      type: "wastage",
      quantity: 6,
      reason: "wilted",
      note: null,
    });
    first.unmount();

    send.mockResolvedValueOnce(answer(94, { type: "wastage", reason: "wilted", onHandDelta: -6 }));
    renderDrawer();
    const notice = await screen.findByRole("alert", { name: "Stock change not confirmed" });
    expect(notice).toHaveTextContent("Write-off (wastage) of Clay diya");
    await user.click(within(notice).getByRole("button", { name: "Send again" }));
    await screen.findByText(/^Wastage recorded/);
    expect(send.mock.calls[1]).toEqual([
      adminScope,
      "prod-1",
      "write-offs",
      kept.payload,
      kept.key,
    ]);
  });

  it("reviews a write-off's key conflict against the matching movements before archiving it", async () => {
    send.mockRejectedValue(problemWithTrace(409, "idempotency_conflict", "00-wo-conflict"));
    listMovements.mockResolvedValue(
      movementPage([
        movement({
          id: "m-4",
          number: 4,
          type: "damage",
          reason: "broken",
          onHandBefore: 100,
          onHandDelta: -5,
          onHandAfter: 95,
        }),
      ]),
    );
    const user = userEvent.setup();
    renderDrawer();
    const form = await openWriteOff(user);
    await user.click(form.getByRole("radio", { name: /^Damage/ }));
    await user.click(form.getByRole("radio", { name: "Broken" }));
    await user.type(quantityField(form), "5");
    await review(user, form);
    await user.click(
      within(await screen.findByRole("dialog", { name: "Confirm write-off" })).getByRole("button", {
        name: "Record write-off",
      }),
    );

    const notice = await screen.findByRole("alert", { name: "Stock change needs review" });
    expect(within(notice).queryByRole("button", { name: /Send again|Dismiss/ })).toBeNull();
    expect(screen.getByRole("button", { name: "Adjust stock" })).toBeDisabled();
    const original = readPending(pendingStorageKey("user-1", adminScope, "prod-1", "write-offs"))!;

    await user.click(within(notice).getByRole("button", { name: "Review and resolve" }));
    const dialog = within(await screen.findByRole("dialog", { name: "Review refused request" }));
    expect(dialog.getByRole("region", { name: "Original request" })).toHaveTextContent(
      original.key,
    );
    expect(dialog.getByText(/00-wo-conflict/)).toBeInTheDocument();
    expect(await dialog.findByText(/#4 .* Damage \u22125 packs .* Broken/)).toBeInTheDocument();
    expect(
      dialog.getByText(/Latest damage write-offs in the movement history/),
    ).toBeInTheDocument();
    expect(listMovements).toHaveBeenLastCalledWith(
      adminScope,
      "prod-1",
      expect.objectContaining({ types: ["damage"], page: 1 }),
      expect.anything(),
    );
    expect(dialog.getByText(/80 available/)).toBeInTheDocument();
    const archive = dialog.getByRole("button", { name: "Archive request and unlock" });
    expect(archive).toBeDisabled();
    await user.click(dialog.getByRole("checkbox", { name: /I have checked the movement history/ }));
    await user.click(archive);

    expect(await screen.findByText(/The refused request was archived/)).toBeInTheDocument();
    expect(readArchive("user-1", "prod-1").map((entry) => entry.record)).toEqual([original]);
    expect(screen.getByRole("button", { name: "Write off stock" })).toBeEnabled();
    expect(send).toHaveBeenCalledTimes(1);
  });

  it("re-checks the stock before sending and shows the confirmation again with the new figures", async () => {
    let current = stock;
    get.mockImplementation(() => Promise.resolve(detail(current)));
    send.mockResolvedValue(answer(95, { onHandDelta: 5 }));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openAdjustment(user);
    await user.type(changeField(form), "5");
    await user.click(form.getByRole("radio", { name: /^Found/ }));
    await review(user, form);
    const confirm = within(await screen.findByRole("dialog", { name: "Confirm adjustment" }));
    expect(confirm.getByText("100 → 105 packs (estimate)")).toBeInTheDocument();

    current = inventoryItem({ onHand: 90, reserved: 20, available: 70, version: "v2" });
    await user.click(confirm.getByRole("button", { name: "Record adjustment" }));
    expect(await confirm.findByText(/changed since you opened this form/)).toBeInTheDocument();
    expect(confirm.getByText("90 → 95 packs (estimate)")).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
    expect(localStorage.length).toBe(0);

    await user.click(confirm.getByRole("button", { name: "Record adjustment" }));
    await screen.findByText(/^Adjustment recorded/);
    expect(send).toHaveBeenCalledTimes(1);
  });

  it("returns a stale write-off to the form when the new stock no longer allows it", async () => {
    let current = stock;
    get.mockImplementation(() => Promise.resolve(detail(current)));
    const user = userEvent.setup();
    renderDrawer();
    const form = await openWriteOff(user);
    await user.click(form.getByRole("radio", { name: /^Damage/ }));
    await user.click(form.getByRole("radio", { name: "Damaged" }));
    await user.type(quantityField(form), "80");
    await review(user, form);

    current = inventoryItem({ onHand: 100, reserved: 30, available: 70, version: "v2" });
    await user.click(
      within(await screen.findByRole("dialog", { name: "Confirm write-off" })).getByRole("button", {
        name: "Record write-off",
      }),
    );
    const again = within(await screen.findByRole("dialog", { name: "Write off stock" }));
    expect(
      await again.findByText(/it no longer allows this change. Nothing was sent./),
    ).toBeInTheDocument();
    expect(quantityField(again)).toHaveAccessibleDescription(
      "At most 70 packs can be removed: 100 are on hand, and 30 of them are reserved for orders.",
    );
    expect(send).not.toHaveBeenCalled();
    expect(localStorage.length).toBe(0);
  });

  it("sends nothing while another tab holds the product's lock", async () => {
    const user = userEvent.setup();
    renderDrawer();
    const form = await openWriteOff(user);
    await user.click(form.getByRole("radio", { name: /^Damage/ }));
    await user.click(form.getByRole("radio", { name: "Broken" }));
    await user.type(quantityField(form), "1");
    await review(user, form);
    const confirm = within(await screen.findByRole("dialog", { name: "Confirm write-off" }));

    const lockName = productLockName("user-1", "shop-1", "prod-1");
    let release: () => void = () => {};
    void locks.request(lockName, () => new Promise<void>((resolve) => (release = resolve)));
    await waitFor(() => expect(locks.isHeld(lockName)).toBe(true));
    await user.click(confirm.getByRole("button", { name: "Record write-off" }));
    expect(
      await confirm.findByText(/being changed in another tab or window right now/),
    ).toBeInTheDocument();
    expect(send).not.toHaveBeenCalled();
    expect(localStorage.length).toBe(0);
    release();
  });

  it("turns adjustments and write-offs off where the browser has no Web Locks", async () => {
    installFakeLocks(null);
    renderDrawer();
    expect(
      await screen.findByText(/Stock changes are turned off in this browser/),
    ).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: "Adjust stock" })).toBeDisabled();
    expect(screen.getByRole("button", { name: "Write off stock" })).toBeDisabled();
  });
});
