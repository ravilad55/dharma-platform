import { act as reactAct, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { PortalRole } from "@/features/auth/roles";
import { networkFailure, problem, timeoutFailure } from "@/features/inventory/testErrors";
import { renderAsSignedIn } from "@/test/render";

import { orderApi } from "./api";
import { orderKeys } from "./hooks";
import { OrderDetailView } from "./OrderDetailView";
import { actionResult, orderDetail, orderSummary, shopId } from "./testData";
import type { OrderActionResult, OrderScope } from "./types";

vi.mock("./api", () => ({ orderApi: { get: vi.fn(), act: vi.fn() } }));
const get = vi.mocked(orderApi.get);
const act = vi.mocked(orderApi.act);

const scope: OrderScope = { kind: "shop", shopId };
const open = () =>
  renderAsSignedIn(<OrderDetailView scope={scope} orderId="order-1" />, [PortalRole.PoojaShop]);
const button = (name: string) => screen.findByRole("button", { name });
const confirmed = () => orderDetail({ status: 2, version: "o2" });
const keyOf = (call: number) => act.mock.calls[call]![3];

beforeEach(() => {
  get.mockReset().mockResolvedValue(orderDetail());
  act.mockReset().mockResolvedValue(actionResult());
});

describe("order actions by status", () => {
  it.each([
    [1, ["Confirm order", "Cancel order"]],
    [2, ["Start processing", "Cancel order"]],
    [3, ["Mark ready", "Cancel order"]],
    [4, ["Dispatch order", "Cancel order"]],
    [5, ["Mark as Delivered"]],
    [6, []],
    [7, []],
    [42, []],
  ])("offers in status %i: %j", async (status, names) => {
    get.mockResolvedValue(orderDetail({ status }));
    open();
    const panel = await screen.findByRole("region", { name: "Order actions" });
    expect(
      within(panel)
        .queryAllByRole("button")
        .map((element) => element.textContent),
    ).toEqual(names);
    if (names.length === 0) expect(panel).toHaveTextContent("No action is available");
  });

  it("warns when the time to confirm has passed", async () => {
    get.mockResolvedValue(orderDetail({ confirmBeforeUtc: "2020-01-01T00:00:00Z" }));
    open();
    expect(await screen.findByText(/time to confirm this order ended/)).toBeVisible();
  });
});

describe("a successful order action", () => {
  it("reads the order again and marks lists, counts and stock for renewal", async () => {
    const { queryClient } = open();
    queryClient.setQueryData(orderKeys.summary(scope, {}), orderSummary());
    queryClient.setQueryData(["inventory", "x"], {});
    const confirm = await button("Confirm order");
    get.mockResolvedValue(confirmed());
    await userEvent.setup().click(confirm);

    const result = await screen.findByText("The order is now in status Confirmed.");
    expect(result.closest('[role="status"]')).toHaveFocus();
    expect(await button("Start processing")).toBeEnabled();
    expect(act).toHaveBeenCalledTimes(1);
    expect(act.mock.calls[0]).toEqual([
      scope,
      expect.objectContaining({ id: "order-1", version: "o1" }),
      "confirm",
      expect.stringMatching(/^[\x21-\x7e]{1,100}$/),
      undefined,
    ]);
    expect(get).toHaveBeenCalledTimes(2);
    expect(queryClient.getQueryState(orderKeys.summary(scope, {}))?.isInvalidated).toBe(true);
    expect(queryClient.getQueryState(["inventory", "x"])?.isInvalidated).toBe(true);
  });

  it("sends one request for a double click, and shows progress until the answer is there", async () => {
    let answer!: (result: OrderActionResult) => void;
    act.mockReturnValue(new Promise((resolve) => (answer = resolve)));
    open();
    const confirm = await button("Confirm order");
    // Both clicks before React can render the disabled button.
    reactAct(() => {
      confirm.click();
      confirm.click();
    });
    expect(await screen.findByText(/waiting for the server/)).toBeVisible();
    expect(confirm).toBeDisabled();
    expect(await button("Cancel order")).toBeDisabled();
    expect(screen.queryByText(/is now in status/)).toBeNull();
    expect(act).toHaveBeenCalledTimes(1);
    get.mockResolvedValue(confirmed());
    answer(actionResult());
    expect(await screen.findByText("The order is now in status Confirmed.")).toBeVisible();
  });

  it("says so when the order was in that status already", async () => {
    act.mockResolvedValue(actionResult({ changed: false }));
    open();
    await userEvent.setup().click(await button("Confirm order"));
    expect(await screen.findByText(/already in status Confirmed/)).toBeVisible();
  });

  it("asks before dispatching", async () => {
    get.mockResolvedValue(orderDetail({ status: 4 }));
    act.mockResolvedValue(actionResult({ status: 5 }));
    open();
    const user = userEvent.setup();
    await user.click(await button("Dispatch order"));
    const dialog = await screen.findByRole("dialog", { name: "Dispatch order DRM-0001?" });
    expect(act).not.toHaveBeenCalled();
    get.mockResolvedValue(orderDetail({ status: 5, version: "o2" }));
    await user.click(within(dialog).getByRole("button", { name: "Dispatch order" }));
    const result = await screen.findByText("The order is now in status Dispatched.");
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    await waitFor(() => expect(result.closest('[role="status"]')).toHaveFocus());
  });
});

describe("cancelling an order", () => {
  async function openDialog() {
    open();
    const user = userEvent.setup();
    await user.click(await button("Cancel order"));
    const dialog = await screen.findByRole("dialog", { name: "Cancel order DRM-0001?" });
    const choose = async (reason: string) => {
      await user.click(within(dialog).getByRole("combobox", { name: /Reason/ }));
      await user.click(await screen.findByRole("option", { name: reason }));
    };
    const submit = () => user.click(within(dialog).getByRole("button", { name: "Cancel order" }));
    return { user, dialog, choose, submit };
  }

  it("sends nothing until it is confirmed with a reason", async () => {
    const { user, dialog, submit } = await openDialog();
    await submit();
    expect(await within(dialog).findByText("Choose a reason.")).toBeVisible();
    await user.click(within(dialog).getByRole("button", { name: "Keep order" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(act).not.toHaveBeenCalled();
  });

  it("needs a note without contact details for another reason", async () => {
    const { user, dialog, choose, submit } = await openDialog();
    await choose("Other");
    await submit();
    expect(await within(dialog).findByText(/reason "Other" needs one/)).toBeVisible();
    await user.type(within(dialog).getByRole("textbox", { name: /Note/ }), "Call 98765 43210");
    expect(await within(dialog).findByText(/Leave out phone numbers.*7 or more/)).toBeVisible();
    await submit();
    expect(act).not.toHaveBeenCalled();
  });

  it("sends the reason and closes after the server confirmed it", async () => {
    act.mockResolvedValue(actionResult({ status: 7 }));
    const { choose, submit } = await openDialog();
    await choose("Out of stock");
    get.mockResolvedValue(orderDetail({ status: 7, version: "o2" }));
    await submit();
    expect(await screen.findByText("The order is now in status Cancelled.")).toBeVisible();
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(act.mock.calls[0]!.slice(2)).toEqual([
      "cancel",
      expect.any(String),
      { reason: "out_of_stock", note: null },
    ]);
  });

  it("stays open with the server's message on the field", async () => {
    act.mockRejectedValueOnce(problem(400, "order_invalid", { note: ["Shorten the note."] }));
    const { dialog, choose, submit } = await openDialog();
    await choose("Customer request");
    await submit();
    expect(await within(dialog).findByText("Shorten the note.")).toBeVisible();
    expect(within(dialog).getByRole("button", { name: "Cancel order" })).toBeEnabled();
  });
});

describe("a failed order action", () => {
  it.each([
    [409, "order_state_conflict", /current status does not allow this/],
    [409, "order_expired", /so the order was cancelled/],
    [409, "reservation_missing", /No stock is reserved/],
    [409, "shop_inactive", /shop is inactive/],
    [409, "order_busy", /changed by someone else right now/],
    [412, "version_mismatch", /changed by someone else/],
  ])("%i %s: explains it and shows the order as it is now", async (status, code, text) => {
    act.mockRejectedValue(problem(status, code));
    open();
    const confirm = await button("Confirm order");
    get.mockResolvedValue(orderDetail({ status: 7, version: "o2" }));
    await userEvent.setup().click(confirm);
    const alert = (await screen.findByText(text)).closest('[role="alert"]');
    expect(alert).toHaveTextContent("was not carried out");
    expect(alert).not.toHaveTextContent("server detail");
    expect(screen.queryByRole("button", { name: "Confirm order" })).toBeNull();
    expect(get).toHaveBeenCalledTimes(2);
  });

  it("hides the order when it is no longer the caller's", async () => {
    act.mockRejectedValue(problem(404, "order_not_found"));
    open();
    const confirm = await button("Confirm order");
    get.mockRejectedValue(problem(404, "order_not_found"));
    await userEvent.setup().click(confirm);
    expect(await screen.findByText("Order not available")).toBeVisible();
    expect(screen.queryByText("Meera Example")).toBeNull();
  });

  it("uses a new key for a new request", async () => {
    act.mockRejectedValueOnce(problem(409, "shop_inactive"));
    open();
    const user = userEvent.setup();
    await user.click(await button("Confirm order"));
    await screen.findByText(/shop is inactive/);
    await user.click(await button("Confirm order"));
    await screen.findByText(/is now in status/);
    expect(keyOf(1)).not.toBe(keyOf(0));
  });
});

describe("an order action without a clear answer", () => {
  it.each([
    ["no connection", networkFailure()],
    ["a timeout", timeoutFailure()],
    ["an unknown outcome", problem(503, "order_outcome_unknown")],
  ])("after %s: shows what the server recorded", async (_, error) => {
    act.mockRejectedValue(error);
    open();
    const confirm = await button("Confirm order");
    get.mockResolvedValue(confirmed());
    await userEvent.setup().click(confirm);
    expect(await screen.findByText("The order is now in status Confirmed.")).toBeVisible();
    expect(await button("Start processing")).toBeEnabled();
    expect(act).toHaveBeenCalledTimes(1);
  });

  it("reads the order before a retry is possible, and repeats the same request", async () => {
    act.mockRejectedValueOnce(timeoutFailure());
    open();
    const user = userEvent.setup();
    const confirm = await button("Confirm order");
    let answer!: (order: ReturnType<typeof orderDetail>) => void;
    get.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    await user.click(confirm);
    await waitFor(() => expect(get).toHaveBeenCalledTimes(2));
    expect(confirm).toBeDisabled();
    answer(orderDetail());
    expect(await screen.findByText(/has not been recorded so far/)).toBeVisible();
    expect(screen.queryByText(/is now in status/)).toBeNull();

    get.mockResolvedValue(confirmed());
    await user.click(confirm);
    expect(await screen.findByText("The order is now in status Confirmed.")).toBeVisible();
    expect(act).toHaveBeenCalledTimes(2);
    expect(keyOf(1)).toBe(keyOf(0));
    expect(act.mock.calls[1]![1].version).toBe("o1");
  });

  it("does not claim success when the order went another way", async () => {
    act.mockRejectedValue(networkFailure());
    open();
    const confirm = await button("Confirm order");
    get.mockResolvedValue(orderDetail({ status: 7, version: "o2" }));
    await userEvent.setup().click(confirm);
    expect(await screen.findByText(/read again and is now in status Cancelled/)).toBeVisible();
  });

  it("allows nothing while the order cannot be read, and then settles the outcome", async () => {
    act.mockRejectedValue(networkFailure());
    open();
    const user = userEvent.setup();
    const confirm = await button("Confirm order");
    get.mockRejectedValue(networkFailure());
    await user.click(confirm);
    expect(await screen.findByText(/It is not known whether "Confirm order" worked/)).toBeVisible();
    expect(confirm).toBeDisabled();
    expect(await button("Cancel order")).toBeDisabled();

    get.mockResolvedValue(confirmed());
    await user.click(await button("Check again"));
    expect(await screen.findByText("The order is now in status Confirmed.")).toBeVisible();
    expect(await button("Start processing")).toBeEnabled();
    expect(act).toHaveBeenCalledTimes(1);
  });
});
