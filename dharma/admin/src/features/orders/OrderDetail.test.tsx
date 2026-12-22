import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { PortalRole } from "@/features/auth/roles";
import { networkFailure, problem } from "@/features/inventory/testErrors";
import { renderAsSignedIn } from "@/test/render";

import { orderApi } from "./api";
import { OrderDetailView } from "./OrderDetailView";
import { orderDetail, shopId } from "./testData";
import type { OrderScope } from "./types";

vi.mock("./api", () => ({ orderApi: { get: vi.fn(), act: vi.fn() } }));
const get = vi.mocked(orderApi.get);

const admin: OrderScope = { kind: "admin" };
const shop: OrderScope = { kind: "shop", shopId };

function open(scope: OrderScope = admin) {
  const role = scope.kind === "admin" ? PortalRole.Admin : PortalRole.PoojaShop;
  return renderAsSignedIn(<OrderDetailView scope={scope} orderId="order-1" />, [role]);
}
const region = (name: string) => screen.findByRole("region", { name });

beforeEach(() => {
  get.mockReset().mockResolvedValue(orderDetail());
});

describe("order details", () => {
  it("shows the order, its customer, shop, items and prices", async () => {
    open();
    expect(
      await screen.findByRole("heading", { level: 1, name: "Order DRM-0001" }),
    ).toBeInTheDocument();
    expect(await region("Order")).toHaveTextContent(/Confirm by.*2099/);
    const customer = await region("Customer and delivery");
    for (const text of [
      "Meera Example",
      "+910000000001",
      "1 Test Street",
      "Second floor",
      "Hyderabad, Telangana 500001",
      "India",
    ]) {
      expect(customer).toHaveTextContent(text);
    }
    expect(await region("Shop")).toHaveTextContent("Lakshmi Stores");
    const cells = within(screen.getByRole("table", { name: "Ordered items" }))
      .getAllByRole("cell")
      .map((cell) => cell.textContent);
    expect(cells).toEqual(["Brass diyaSKU DIYA-1", "4", "₹250.00", "₹1,000.00"]);
    expect((await region("Price")).textContent).toBe(
      "PriceSubtotal₹1,000.00Tax₹180.00Discount−₹50.00Delivery charge₹40.00Total₹1,170.00",
    );
    expect(await region("Status history")).toHaveTextContent(/Placed \(Pending\).*Customer/);
    expect(document.body.textContent).not.toMatch(/payment|paid/i);
  });

  it("says what is missing instead of inventing it", async () => {
    get.mockResolvedValue(orderDetail({ delivery: null, confirmBeforeUtc: null, history: [] }));
    open();
    expect(await region("Customer and delivery")).toHaveTextContent(
      "No delivery details are stored with this order.",
    );
    expect(await region("Order")).toHaveTextContent("Confirm byNo deadline");
    expect(await region("Status history")).toHaveTextContent("No status changes are recorded.");
  });

  it("leaves out missing address lines and marks empty values", async () => {
    const { delivery } = orderDetail();
    get.mockResolvedValue(
      orderDetail({
        discountAmount: 0,
        delivery: { ...delivery!, contactPhone: "", addressLine2: null },
      }),
    );
    open();
    const values = within(await region("Customer and delivery"))
      .getAllByRole("definition")
      .map((value) => value.textContent);
    expect(values).toEqual([
      "Meera Example",
      "Not given",
      "1 Test Street\nHyderabad, Telangana 500001\nIndia",
    ]);
    expect(await region("Price")).toHaveTextContent("Discount₹0.00");
  });

  it("does not tell an owner which administrator changed the order", async () => {
    get.mockResolvedValue(
      orderDetail({
        status: 7,
        history: [
          {
            fromStatus: 1,
            toStatus: 7,
            actor: "admin",
            reason: "out_of_stock",
            occurredAtUtc: "2026-12-20T08:00:00Z",
          },
        ],
      }),
    );
    open(shop);
    expect(get.mock.calls[0]!.slice(0, 2)).toEqual([shop, "order-1"]);
    expect(await region("Status history")).toHaveTextContent(
      /Pending to Cancelled.*Dharma administrator · Out of stock/,
    );
  });

  it.each([
    [403, "forbidden"],
    [404, "order_not_found"],
    [404, "shop_not_found"],
  ])("answers %i %s alike, without saying whether the order exists", async (status, code) => {
    get.mockRejectedValue(problem(status, code));
    open(shop);
    expect(await screen.findByText("Order not available")).toBeVisible();
    expect(screen.getByRole("heading", { level: 1 })).toHaveTextContent(/^Order$/);
    expect(screen.queryByRole("button")).toBeNull();
  });

  it("removes the customer's data from the screen when access ends", async () => {
    open(shop);
    await screen.findByText("Meera Example");
    get.mockRejectedValue(problem(403, "forbidden"));
    await userEvent.setup().click(screen.getByRole("button", { name: "Refresh" }));
    expect(await screen.findByText("Order not available")).toBeVisible();
    expect(screen.queryByText("Meera Example")).toBeNull();
  });

  it("shows loading, then an error, and loads again on request", async () => {
    get.mockRejectedValueOnce(networkFailure());
    open();
    expect(screen.getByRole("status", { name: "Loading order" })).toBeInTheDocument();
    await userEvent.setup().click(await screen.findByRole("button", { name: "Try again" }));
    expect(await screen.findByText("Meera Example")).toBeVisible();
  });

  it("does not keep the order in memory after the page is closed", async () => {
    const { queryClient, unmount } = open();
    await screen.findByText("Meera Example");
    unmount();
    await waitFor(() => expect(queryClient.getQueryCache().getAll()).toHaveLength(0));
  });

  it("allows no action after a failed refresh, until the order was read again", async () => {
    open();
    const user = userEvent.setup();
    const confirm = await screen.findByRole("button", { name: "Confirm order" });
    get.mockRejectedValueOnce(networkFailure());
    await user.click(screen.getByRole("button", { name: "Refresh" }));
    expect(await screen.findByText(/may be out of date/)).toBeVisible();
    expect(confirm).toBeDisabled();
    await user.click(screen.getByRole("button", { name: "Check again" }));
    await waitFor(() => expect(confirm).toBeEnabled());
    expect(screen.queryByText(/may be out of date/)).toBeNull();
  });
});
