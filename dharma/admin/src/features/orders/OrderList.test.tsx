import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { PortalRole } from "@/features/auth/roles";
import { shopApi } from "@/features/catalog/api";
import { paged } from "@/features/catalog/testData";
import { networkFailure, problem } from "@/features/inventory/testErrors";
import { renderAsSignedIn } from "@/test/render";

import { orderApi } from "./api";
import { MyShopOrdersPage } from "./MyShopOrdersPage";
import { OrdersPage } from "./OrdersPage";
import { orderRow, orderSummary, otherShopId, shopId } from "./testData";

vi.mock("./api", () => ({
  orderApi: { list: vi.fn(), summary: vi.fn(), get: vi.fn(), act: vi.fn() },
}));
vi.mock("@/features/catalog/api", () => ({
  categoryAdminApi: {},
  productAdminApi: {},
  shopApi: { listAll: vi.fn(), listOwned: vi.fn() },
}));

const list = vi.mocked(orderApi.list);
const summary = vi.mocked(orderApi.summary);
type Shops = Awaited<ReturnType<typeof shopApi.listOwned>>;
const shops = [
  { id: shopId, name: "Lakshmi Stores", isActive: true },
  { id: otherShopId, name: "Ganesh Mart", isActive: true },
] as Shops;

beforeEach(() => {
  list.mockReset().mockResolvedValue(paged([orderRow()]));
  summary.mockReset().mockResolvedValue(orderSummary({ 1: 4, 2: 7 }));
  vi.mocked(shopApi.listAll)
    .mockReset()
    .mockResolvedValue(shops as Awaited<ReturnType<typeof shopApi.listAll>>);
  vi.mocked(shopApi.listOwned).mockReset().mockResolvedValue(shops);
});

const openAdmin = (path = "/orders") => renderAsSignedIn(<OrdersPage />, [PortalRole.Admin], path);
const openOwner = (path = "/my-shop/orders") =>
  renderAsSignedIn(<MyShopOrdersPage />, [PortalRole.PoojaShop], path);
const lastQuery = () => list.mock.lastCall![1];

describe("orders list", () => {
  it("shows each order with links to its details", async () => {
    openAdmin();
    const row = (await screen.findByText("DRM-0001")).closest("tr")!;
    expect(row).toHaveTextContent("Lakshmi Stores");
    expect(row).toHaveTextContent("Confirmed");
    expect(row).toHaveTextContent("₹1,234.502 products");
    expect(row).toHaveTextContent("2026");
    for (const link of within(row).getAllByRole("link")) {
      expect(link).toHaveAttribute("href", "/orders/order-1");
    }
    expect(within(row).getByRole("link", { name: "View details of order DRM-0001" })).toBeVisible();
    expect(list).toHaveBeenCalledTimes(1);
    expect(list.mock.calls[0]!.slice(0, 2)).toEqual([
      { kind: "admin" },
      expect.objectContaining({ page: 1, pageSize: 20, status: undefined }),
    ]);
  });

  it("shows no contact data, even if a response carried some", async () => {
    const row = { ...orderRow(), contactPhone: "+910000000001", customerName: "Meera Example" };
    list.mockResolvedValue(paged([row]));
    openAdmin();
    await screen.findByText("DRM-0001");
    expect(document.body.textContent).not.toContain("0000000001");
  });

  it("tells until when a pending order must be confirmed", async () => {
    list.mockResolvedValue(
      paged([
        orderRow({ id: "a", status: 1, confirmBeforeUtc: "2099-01-01T00:00:00Z" }),
        orderRow({ id: "b", status: 1, confirmBeforeUtc: "2020-01-01T00:00:00Z" }),
        orderRow({ id: "c", status: 1, confirmBeforeUtc: null }),
      ]),
    );
    openAdmin();
    expect(await screen.findAllByText(/Confirm by/)).toHaveLength(1);
    expect(screen.getAllByText("Time to confirm has passed")).toHaveLength(1);
  });

  it("asks the server for the next page and for another page size", async () => {
    list.mockResolvedValue({ items: [orderRow()], page: 1, pageSize: 20, totalCount: 45 });
    const { router } = openAdmin("/orders?status=2");
    const user = userEvent.setup();
    await user.click(await screen.findByRole("button", { name: /next page/i }));
    await waitFor(() => expect(lastQuery()).toMatchObject({ page: 2, status: 2 }));
    expect(router.state.location.search).toBe("?status=2&page=2");

    await user.click(screen.getByRole("combobox", { name: /rows per page/i }));
    await user.click(await screen.findByRole("option", { name: "50" }));
    await waitFor(() => expect(lastQuery()).toMatchObject({ page: 1, pageSize: 50 }));
    expect(summary).toHaveBeenCalledTimes(1);
  });

  it("goes to the last page when the asked one no longer exists", async () => {
    list.mockImplementation((_, query) =>
      Promise.resolve({
        items: query.page === 2 ? [orderRow()] : [],
        page: query.page,
        pageSize: 20,
        totalCount: 21,
      }),
    );
    const { router } = openAdmin("/orders?page=9");
    expect(await screen.findByText("DRM-0001")).toBeVisible();
    expect(router.state.location.search).toBe("?page=2");
  });

  it("applies search, status, shop and days to the list, and all but status to the counts", async () => {
    const { router } = openAdmin("/orders?page=3");
    list.mockResolvedValue({ items: [orderRow()], page: 1, pageSize: 20, totalCount: 100 });
    const user = userEvent.setup();
    const form = await screen.findByRole("search", { name: "Filter orders" });
    await user.type(within(form).getByLabelText("Search by order number"), " DRM-00 ");
    await user.click(within(form).getByRole("combobox", { name: "Status" }));
    await user.click(await screen.findByRole("option", { name: "Processing" }));
    await waitFor(() =>
      expect(within(form).getByRole("combobox", { name: "Shop" })).not.toHaveAttribute(
        "aria-disabled",
      ),
    );
    await user.click(within(form).getByRole("combobox", { name: "Shop" }));
    await user.click(await screen.findByRole("option", { name: "Ganesh Mart" }));
    await user.type(within(form).getByLabelText("Placed from"), "2026-12-01");
    await user.type(within(form).getByLabelText("Placed until"), "2026-12-05");
    await user.click(within(form).getByRole("button", { name: "Apply filters" }));

    await waitFor(() =>
      expect(lastQuery()).toMatchObject({
        search: "DRM-00",
        status: 3,
        shopId: otherShopId,
        page: 1,
      }),
    );
    expect(new Date(lastQuery().from!)).toEqual(new Date(2026, 11, 1));
    expect(new Date(lastQuery().to!)).toEqual(new Date(2026, 11, 6));
    expect(summary.mock.lastCall![1]).toEqual({
      search: "DRM-00",
      shopId: otherShopId,
      from: lastQuery().from,
      to: lastQuery().to,
    });

    await user.click(within(form).getByRole("button", { name: "Clear" }));
    await waitFor(() => expect(router.state.location.search).toBe(""));
    expect(within(form).getByLabelText("Search by order number")).toHaveValue("");
  });

  it("sends nothing for unchanged or invalid filters", async () => {
    openAdmin();
    const user = userEvent.setup();
    await screen.findByText("DRM-0001");
    const apply = screen.getByRole("button", { name: "Apply filters" });
    await user.dblClick(apply);
    const search = screen.getByLabelText("Search by order number");
    await user.type(search, "9876543210");
    await user.click(apply);
    expect(await screen.findByText(/looks like a phone number/)).toBeVisible();
    expect(search).toBeInvalid();
    expect(list).toHaveBeenCalledTimes(1);
    expect(summary).toHaveBeenCalledTimes(1);
  });

  it("refreshes once, however often the button is pressed", async () => {
    openAdmin();
    await screen.findByText("DRM-0001");
    const refresh = screen.getByRole("button", { name: "Refresh" });
    await waitFor(() => expect(refresh).toBeEnabled());
    list.mockReturnValue(new Promise(() => undefined));
    await userEvent.setup().click(refresh);
    expect(refresh).toBeDisabled();
    refresh.click();
    expect(list).toHaveBeenCalledTimes(2);
  });

  it("shows loading, then an error, and loads again on request", async () => {
    list.mockRejectedValueOnce(networkFailure());
    openAdmin();
    expect(screen.getByRole("status", { name: "Loading orders" })).toBeInTheDocument();
    expect(await screen.findByText(/Unable to reach the Dharma server/)).toBeVisible();
    await userEvent.setup().click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByText("DRM-0001")).toBeVisible();
  });

  it("tells an empty list from filters without a match", async () => {
    list.mockResolvedValue(paged([]));
    const first = openAdmin();
    expect(await screen.findByText("No orders yet")).toBeVisible();
    first.unmount();
    openAdmin("/orders?status=7");
    expect(await screen.findByText("No orders match these filters")).toBeVisible();
  });
});

describe("order counts", () => {
  it("shows the server's counts, not those of the page, and 0 for statuses without orders", async () => {
    openAdmin();
    for (const [label, count] of [
      ["Total orders", 11],
      ["Pending", 4],
      ["Confirmed", 7],
      ["Processing", 0],
      ["Ready", 0],
      ["Dispatched", 0],
      ["Delivered", 0],
      ["Cancelled", 0],
    ] as const) {
      expect(await screen.findByRole("button", { name: `${label} ${count}` })).toBeVisible();
    }
  });

  it("filters the list by the chosen card, and shows all again on a second press", async () => {
    openAdmin();
    const user = userEvent.setup();
    const card = await screen.findByRole("button", { name: "Pending 4" });
    expect(card).toHaveAttribute("aria-pressed", "false");
    await user.click(card);
    await waitFor(() => expect(lastQuery().status).toBe(1));
    expect(card).toHaveAttribute("aria-pressed", "true");
    expect(screen.getByRole("combobox", { name: "Status" })).toHaveTextContent("Pending");
    await user.click(card);
    await waitFor(() => expect(card).toHaveAttribute("aria-pressed", "false"));
    // The counts do not depend on the status, and the first list was still known.
    expect(summary).toHaveBeenCalledTimes(1);
  });

  it("shows a missing count as a dash, and offers another try after an error", async () => {
    summary.mockRejectedValueOnce(problem(500, "x"));
    openAdmin();
    expect(await screen.findByText(/order counts could not be loaded/)).toBeVisible();
    expect(screen.getByRole("button", { name: "Pending —" })).toBeVisible();
    expect(await screen.findByText("DRM-0001")).toBeVisible();
    await userEvent.setup().click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("button", { name: "Pending 4" })).toBeVisible();
  });
});

describe("a shop owner's orders", () => {
  it("asks only for the owned shop and offers no shop filter", async () => {
    vi.mocked(shopApi.listOwned).mockResolvedValue(shops.slice(0, 1));
    openOwner();
    expect(await screen.findByText("DRM-0001")).toHaveAttribute(
      "href",
      `/my-shop/orders/${shopId}/order-1`,
    );
    expect(list.mock.calls[0]![0]).toEqual({ kind: "shop", shopId });
    expect(summary.mock.calls[0]![0]).toEqual({ kind: "shop", shopId });
    expect(screen.queryByRole("combobox", { name: "Shop" })).toBeNull();
    expect(shopApi.listAll).not.toHaveBeenCalled();
  });

  it("keeps the choice between several own shops in the address", async () => {
    const { router } = openOwner("/my-shop/orders?page=1&status=2");
    const user = userEvent.setup();
    await user.click(await screen.findByRole("combobox", { name: "Shop" }));
    await user.click(await screen.findByRole("option", { name: "Ganesh Mart" }));
    await waitFor(() =>
      expect(list.mock.lastCall![0]).toEqual({ kind: "shop", shopId: otherShopId }),
    );
    expect(router.state.location.search).toBe(`?status=2&shopId=${otherShopId}`);
  });

  it("never asks for a shop from the address that is not the caller's", async () => {
    openOwner("/my-shop/orders?shopId=33333333-3333-4333-8333-333333333333");
    await screen.findByText("DRM-0001");
    expect(list.mock.calls.map(([scope]) => scope)).toEqual([{ kind: "shop", shopId }]);
  });

  it("asks for no orders without a shop", async () => {
    vi.mocked(shopApi.listOwned).mockResolvedValue([]);
    openOwner();
    expect(await screen.findByText("No shop yet")).toBeVisible();
    expect(list).not.toHaveBeenCalled();
  });
});
