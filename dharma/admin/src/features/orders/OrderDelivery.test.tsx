import { act as reactAct, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { Route, Routes } from "react-router";

import { PortalRole } from "@/features/auth/roles";
import { shopApi } from "@/features/catalog/api";
import { paged } from "@/features/catalog/testData";
import { networkFailure, problem, timeoutFailure } from "@/features/inventory/testErrors";
import { renderAsSignedIn } from "@/test/render";

import { orderApi } from "./api";
import { MyShopOrderDetailPage } from "./MyShopOrderDetailPage";
import { MyShopOrdersPage } from "./MyShopOrdersPage";
import { OrderDetailPage } from "./OrderDetailPage";
import { OrderDetailView } from "./OrderDetailView";
import { OrdersPage } from "./OrdersPage";
import { actionResult, orderDetail, orderRow, orderSummary, otherShopId, shopId } from "./testData";
import type { OrderActionResult, OrderDetail, OrderScope } from "./types";

/** Mark as Delivered: OutForDelivery (5) → Delivered (6), final (docs/architecture/05-api-contract.md, "Deliver an order"). */

vi.mock("./api", () => ({
  orderApi: { list: vi.fn(), summary: vi.fn(), get: vi.fn(), act: vi.fn() },
}));
vi.mock("@/features/catalog/api", () => ({
  categoryAdminApi: {},
  productAdminApi: {},
  shopApi: { listAll: vi.fn(), listOwned: vi.fn() },
}));
const get = vi.mocked(orderApi.get);
const act = vi.mocked(orderApi.act);

const admin: OrderScope = { kind: "admin" };
const shop: OrderScope = { kind: "shop", shopId };
const dispatchedAt = "2026-12-20T09:00:00Z";
const deliveredAt = "2026-12-21T10:15:00Z";

const dispatched = () =>
  orderDetail({
    status: 5,
    version: "o5",
    confirmBeforeUtc: null,
    history: [
      ...orderDetail().history,
      { fromStatus: 4, toStatus: 5, actor: "partner", reason: null, occurredAtUtc: dispatchedAt },
    ],
  });
const delivered = (actor = "partner"): OrderDetail => ({
  ...dispatched(),
  status: 6,
  version: "o6",
  updatedAtUtc: deliveredAt,
  history: [
    ...dispatched().history,
    { fromStatus: 5, toStatus: 6, actor, reason: null, occurredAtUtc: deliveredAt },
  ],
});
const answer = (overrides: Partial<OrderActionResult> = {}) =>
  actionResult({
    action: "deliver",
    fromStatus: 5,
    status: 6,
    version: "o6",
    occurredAtUtc: deliveredAt,
    ...overrides,
  });

beforeEach(() => {
  get.mockReset().mockResolvedValue(dispatched());
  act.mockReset().mockResolvedValue(answer());
});

const open = (scope: OrderScope = shop) =>
  renderAsSignedIn(<OrderDetailView scope={scope} orderId="order-1" />, [
    scope.kind === "admin" ? PortalRole.Admin : PortalRole.PoojaShop,
  ]);
const markButton = () => screen.findByRole("button", { name: "Mark as Delivered" });
const keyOf = (call: number) => act.mock.calls[call]![3];

async function openDialog(user: ReturnType<typeof userEvent.setup>) {
  await user.click(await markButton());
  const dialog = await screen.findByRole("dialog", { name: "Confirm order delivery" });
  return {
    dialog,
    confirm: within(dialog).getByRole("button", { name: "Confirm Delivery" }),
    goBack: within(dialog).getByRole("button", { name: "Go Back" }),
  };
}
const dialogGone = () => waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());

describe("the question before a delivery", () => {
  it("names the order, says that it is final, and starts on the safe button", async () => {
    open();
    const { dialog, goBack } = await openDialog(userEvent.setup());
    expect(dialog).toHaveAccessibleDescription(/Order DRM-0001, Lakshmi Stores/);
    expect(dialog).toHaveAccessibleDescription(
      /Are you sure this order has been physically handed over to the customer\? Once marked as Delivered, this action cannot be reversed\./,
    );
    expect(dialog.textContent).not.toMatch(/pa(id|yment)|cash|stock/i);
    expect(goBack).toHaveFocus();
    expect(act).not.toHaveBeenCalled();
  });

  it.each(["Go Back", "{Enter}", "{Escape}"])("sends nothing when left with %s", async (way) => {
    open();
    const user = userEvent.setup();
    const { goBack } = await openDialog(user);
    if (way === "Go Back") await user.click(goBack);
    else await user.keyboard(way);
    await dialogGone();
    expect(act).not.toHaveBeenCalled();
    expect(get).toHaveBeenCalledTimes(1);
    expect(await markButton()).toBeEnabled();
    await waitFor(async () => expect(await markButton()).toHaveFocus());
    expect(screen.queryByText(/is now in status/)).toBeNull();
  });

  it("can be confirmed with the keyboard alone", async () => {
    open();
    const user = userEvent.setup();
    const { confirm } = await openDialog(user);
    await user.tab();
    expect(confirm).toHaveFocus();
    get.mockResolvedValue(delivered());
    await user.keyboard("{Enter}");
    expect(await screen.findByText("The order is now in status Delivered.")).toBeVisible();
    expect(act).toHaveBeenCalledTimes(1);
  });

  it("closes when the order turns out to be delivered already", async () => {
    const { queryClient } = open();
    await openDialog(userEvent.setup());
    get.mockResolvedValue(delivered());
    await reactAct(() => queryClient.refetchQueries());
    await dialogGone();
    expect(screen.queryByRole("button", { name: "Mark as Delivered" })).toBeNull();
    expect(act).not.toHaveBeenCalled();
  });
});

describe("a delivery", () => {
  it.each([
    ["an administrator", admin, "admin"],
    ["the shop's owner", shop, "partner"],
  ])("by %s: is sent once and shown from the server's order", async (_, scope, actor) => {
    open(scope);
    const user = userEvent.setup();
    const { confirm } = await openDialog(user);
    get.mockResolvedValue(delivered(actor));
    await user.click(confirm);

    const result = await screen.findByText("The order is now in status Delivered.");
    await dialogGone();
    await waitFor(() => expect(result.closest('[role="status"]')).toHaveFocus());
    expect(act.mock.calls).toEqual([
      [
        scope,
        expect.objectContaining({ id: "order-1", version: "o5" }),
        "deliver",
        expect.stringMatching(/^[\x21-\x7e]{1,100}$/),
        undefined,
      ],
    ]);
    const panel = screen.getByRole("region", { name: "Order actions" });
    expect(panel).toHaveTextContent("No action is available for an order in status Delivered.");
    expect(screen.queryByRole("button", { name: /Mark as Delivered|Cancel order/ })).toBeNull();
    const event = within(screen.getByRole("region", { name: "Status history" })).getByText(
      /Delivered/,
    );
    expect(event.closest("li")).toHaveTextContent(/2026/);
    expect(screen.getByText("Meera Example")).toBeVisible();
    expect(document.body.textContent).not.toMatch(/payment|paid|collected/i);
  });

  it("sends one request for repeated clicks and claims nothing before the answer", async () => {
    let reply!: (result: OrderActionResult) => void;
    act.mockReturnValue(new Promise((resolve) => (reply = resolve)));
    open();
    const { dialog, confirm, goBack } = await openDialog(userEvent.setup());
    // Every click before React can render the disabled button.
    reactAct(() => {
      confirm.click();
      confirm.click();
      confirm.click();
    });
    await waitFor(() => expect(confirm).toBeDisabled());
    expect(goBack).toBeDisabled();
    expect(dialog).toBeVisible();
    expect(screen.queryByText(/is now in status/)).toBeNull();
    expect(act).toHaveBeenCalledTimes(1);
    get.mockResolvedValue(delivered());
    reply(answer());
    expect(await screen.findByText("The order is now in status Delivered.")).toBeVisible();
    expect(act).toHaveBeenCalledTimes(1);
  });

  it("says so when somebody else had recorded it", async () => {
    act.mockResolvedValue(answer({ fromStatus: 6, changed: false }));
    open();
    const user = userEvent.setup();
    const { confirm } = await openDialog(user);
    get.mockResolvedValue(delivered());
    await user.click(confirm);
    expect(
      await screen.findByText(/already in status Delivered. Nothing was changed/),
    ).toBeVisible();
  });
});

describe("a refused delivery", () => {
  it.each([
    [409, "order_state_conflict", /current status does not allow this/],
    [412, "version_mismatch", /changed by someone else/],
    [409, "order_busy", /changed by someone else right now/],
  ])("%i %s: explains it and shows the order as it is", async (status, code, text) => {
    act.mockRejectedValue(problem(status, code));
    open();
    const user = userEvent.setup();
    const { confirm } = await openDialog(user);
    await user.click(confirm);
    const alert = (await screen.findByText(text)).closest('[role="alert"]');
    expect(alert).toHaveTextContent('"Mark as Delivered" was not carried out.');
    expect(alert).not.toHaveTextContent("server detail");
    expect(screen.queryByText(/is now in status/)).toBeNull();
    expect(get).toHaveBeenCalledTimes(2);
  });

  it.each([
    [403, "forbidden"],
    [404, "order_not_found"],
    [404, "shop_not_found"],
  ])("%i %s: a former owner no longer sees the order", async (status, code) => {
    act.mockRejectedValue(problem(status, code));
    open();
    const user = userEvent.setup();
    const { confirm } = await openDialog(user);
    get.mockRejectedValue(problem(status, code));
    await user.click(confirm);
    expect(await screen.findByText("Order not available")).toBeVisible();
    expect(screen.queryByText("Meera Example")).toBeNull();
    expect(screen.queryByText("DRM-0001", { exact: false })).toBeNull();
  });
});

describe("a delivery without a clear answer", () => {
  const lost = [
    ["no connection", networkFailure()],
    ["a timeout", timeoutFailure()],
    ["an unknown outcome", problem(503, "order_outcome_unknown")],
  ] as const;

  it.each(lost)("after %s: shows the delivery that the server recorded", async (_, error) => {
    act.mockRejectedValue(error);
    open();
    const user = userEvent.setup();
    const { confirm } = await openDialog(user);
    get.mockResolvedValue(delivered());
    await user.click(confirm);
    expect(await screen.findByText("The order is now in status Delivered.")).toBeVisible();
    expect(screen.queryByText(/did not say|not carried out/)).toBeNull();
    expect(act).toHaveBeenCalledTimes(1);
  });

  it.each(lost)("after %s: a retry repeats the same request", async (_, error) => {
    act.mockRejectedValueOnce(error);
    open();
    const user = userEvent.setup();
    await user.click((await openDialog(user)).confirm);
    expect(await screen.findByText(/still in status Dispatched/)).toBeVisible();
    expect(screen.queryByText(/is now in status/)).toBeNull();
    await dialogGone();

    // Asks again, and repeats the request with the same key and version.
    const { confirm } = await openDialog(user);
    expect(act).toHaveBeenCalledTimes(1);
    get.mockResolvedValue(delivered());
    await user.click(confirm);
    expect(await screen.findByText("The order is now in status Delivered.")).toBeVisible();
    expect(act).toHaveBeenCalledTimes(2);
    expect(keyOf(1)).toBe(keyOf(0));
    expect(act.mock.calls[1]![1].version).toBe("o5");
  });

  it("allows nothing while the order cannot be read, and then settles the outcome", async () => {
    act.mockRejectedValue(timeoutFailure());
    open();
    const user = userEvent.setup();
    const { confirm } = await openDialog(user);
    get.mockRejectedValue(networkFailure());
    await user.click(confirm);
    expect(
      await screen.findByText(/It is not known whether "Mark as Delivered" worked/),
    ).toBeVisible();
    await dialogGone();
    expect(await markButton()).toBeDisabled();
    expect(screen.queryByText(/is now in status/)).toBeNull();

    get.mockResolvedValue(delivered());
    await user.click(screen.getByRole("button", { name: "Check again" }));
    expect(await screen.findByText("The order is now in status Delivered.")).toBeVisible();
    expect(act).toHaveBeenCalledTimes(1);
  });
});

/** The real pages of both roles over a small server with one dispatched order. */
describe("from the list to the delivery and back", () => {
  const list = vi.mocked(orderApi.list);
  const summary = vi.mocked(orderApi.summary);
  const owned = [{ id: shopId, name: "Lakshmi Stores", isActive: true }] as Awaited<
    ReturnType<typeof shopApi.listOwned>
  >;
  let order: OrderDetail;

  beforeEach(() => {
    order = dispatched();
    get.mockImplementation(() => Promise.resolve(order));
    act.mockImplementation((scope) => {
      order = delivered(scope.kind === "admin" ? "admin" : "partner");
      return Promise.resolve(answer());
    });
    list.mockReset().mockImplementation((_, query) =>
      // Page 2 exists: 20 other orders are in every answer's count.
      Promise.resolve({
        ...paged(
          query.status === undefined || query.status === order.status
            ? [orderRow({ status: order.status })]
            : [],
        ),
        page: query.page,
        totalCount: 21,
      }),
    );
    summary
      .mockReset()
      .mockImplementation(() =>
        Promise.resolve(orderSummary(order.status === 5 ? { 5: 3, 6: 8 } : { 5: 2, 6: 9 })),
      );
    vi.mocked(shopApi.listAll)
      .mockReset()
      .mockResolvedValue(owned as Awaited<ReturnType<typeof shopApi.listAll>>);
    vi.mocked(shopApi.listOwned).mockReset().mockResolvedValue(owned);
  });

  const pages = (
    <Routes>
      <Route path="/orders" element={<OrdersPage />} />
      <Route path="/orders/:orderId" element={<OrderDetailPage />} />
      <Route path="/my-shop/orders" element={<MyShopOrdersPage />} />
      <Route path="/my-shop/orders/:shopId/:orderId" element={<MyShopOrderDetailPage />} />
    </Routes>
  );

  it.each([
    ["an administrator", PortalRole.Admin, "/orders"],
    ["a shop owner", PortalRole.PoojaShop, "/my-shop/orders"],
  ])("%s: counts, filters and row come from the server again", async (_, role, path) => {
    const { router } = renderAsSignedIn(pages, [role], `${path}?status=5&page=2`);
    const user = userEvent.setup();
    expect(await screen.findByRole("button", { name: "Dispatched 3" })).toBeVisible();
    expect(screen.getByRole("button", { name: "Delivered 8" })).toBeVisible();
    await user.click(await screen.findByRole("link", { name: "DRM-0001" }));
    await user.click((await openDialog(user)).confirm);
    await screen.findByText("The order is now in status Delivered.");
    await dialogGone();

    await user.click(screen.getByRole("link", { name: "Back to orders" }));
    expect(await screen.findByRole("button", { name: "Dispatched 2" })).toBeVisible();
    expect(router.state.location.pathname + router.state.location.search).toBe(
      `${path}?status=5&page=2`,
    );
    await waitFor(() => expect(screen.queryByText("DRM-0001")).toBeNull());

    await user.click(screen.getByRole("button", { name: "Delivered 9" }));
    const row = (await screen.findByText("DRM-0001")).closest("tr");
    expect(row).toHaveTextContent("Delivered");
    expect(act).toHaveBeenCalledTimes(1);
  });

  it("does not even ask for an order of another shop", async () => {
    renderAsSignedIn(pages, [PortalRole.PoojaShop], `/my-shop/orders/${otherShopId}/order-1`);
    expect(await screen.findByText("Order not available")).toBeVisible();
    expect(screen.queryByRole("button", { name: "Mark as Delivered" })).toBeNull();
    expect(get).not.toHaveBeenCalled();
  });
});
