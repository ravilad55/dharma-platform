import { act, fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { noAnswer, Refusal, type Routes, serveApi } from "@/test/fakeApi";

import { asAdmin, asPartner, openPortal } from "../openPortal";
import {
  businessId,
  otherBusinessId,
  outletId,
  outletRow,
  partnerBusiness,
  secondOutletId,
} from "../testData";
import type { FoodMemberRole } from "../types";
import {
  board,
  foodOrder,
  forKitchenStaff,
  kitchenOrder,
  orderId,
  orderPage,
  otherOrderId,
  summary,
} from "./testData";

const businesses = "GET /partner/food/businesses";
const outlets = `GET /partner/food/businesses/${businessId}/outlets`;
const list = `GET /partner/food/businesses/${businessId}/orders`;
const kitchen = `GET /partner/food/outlets/${outletId}/kitchen`;
const orderUrl = `/partner/food/outlets/${outletId}/orders/${orderId}`;
const orderPath = `/partner/food/orders/${outletId}/${orderId}`;

const member = (role: FoodMemberRole = "manager") => ({
  [businesses]: [partnerBusiness({ role, contact: null })],
  [outlets]: [outletRow(), outletRow({ id: secondOutletId, name: "Garden Lane" })],
});

function open(path: string, routes: Routes, who: Parameters<typeof openPortal>[1] = asPartner) {
  const api = serveApi(routes);
  return { api, user: userEvent.setup(), ...openPortal(path, who) };
}

describe("the orders of a business", () => {
  const path = "/partner/food/orders";

  it("shows open orders as cards, with everything that a manager needs", async () => {
    const { api } = open(path, {
      ...member(),
      [list]: orderPage(
        [
          summary(),
          summary({
            id: otherOrderId,
            reference: "FOOD-9XT2B7K3MQ",
            status: "ready_for_pickup",
            fulfilment: "takeaway",
            acceptBefore: null,
            paymentMethod: "online",
            paymentStatus: "succeeded",
            paymentInReview: true,
          }),
        ],
        { counts: { placed: 1, ready_for_pickup: 1, completed: 4 } },
      ),
    });
    const card = within(await screen.findByRole("listitem", { name: "Order FOOD-7K3MQ9XT2B" }));
    for (const text of [
      "New",
      "Delivery",
      "Station Road",
      "Test Customer",
      "3",
      "Cash on delivery",
      "₹735.50",
    ])
      expect(card.getByText(text)).toBeVisible();
    // Counted from the clock of the server, not from the one of this computer.
    expect(card.getByText(/^(5|4) min left$/)).toBeVisible();
    expect(card.getByRole("link", { name: "FOOD-7K3MQ9XT2B" })).toHaveAttribute("href", orderPath);
    const other = within(screen.getByRole("listitem", { name: "Order FOOD-9XT2B7K3MQ" }));
    expect(other.getByText("Online: paid")).toBeVisible();
    expect(other.getByText("Payment in review")).toBeVisible();
    expect(other.queryByText(/left$/)).toBeNull();
    expect(screen.getByRole("button", { name: "Open (2)" })).toHaveAttribute(
      "aria-pressed",
      "true",
    );
    expect(screen.getByRole("button", { name: "Completed (4)" })).toBeVisible();
    expect(screen.getByRole("button", { name: "All (6)" })).toBeVisible();
    expect(api.sent(list)[0]!.params).toMatchObject({
      status: "placed,accepted,preparing,ready_for_pickup,ready_for_dispatch,dispatched",
      page: 1,
    });
    expect(api.unexpected).toEqual([]);
  });

  it("asks the server for every filter, and keeps them in the address", async () => {
    const { api, user, router } = open(path, { ...member(), [list]: orderPage([summary()]) });
    await screen.findByRole("list", { name: "Orders" });
    await user.click(screen.getByRole("button", { name: "Rejected (0)" }));
    await waitFor(() => expect(api.sent(list).at(-1)!.params.status).toBe("rejected"));
    await user.type(screen.getByLabelText("Order reference"), "food-7k3m");
    await user.click(screen.getByRole("combobox", { name: "Outlet" }));
    await user.click(await screen.findByRole("option", { name: "Garden Lane" }));
    await user.click(screen.getByRole("combobox", { name: "Delivery or takeaway" }));
    await user.click(await screen.findByRole("option", { name: "Takeaway" }));
    await user.click(screen.getByRole("combobox", { name: "Payment" }));
    await user.click(await screen.findByRole("option", { name: "Cash" }));
    fireEvent.change(screen.getByLabelText("Received from"), {
      target: { value: "2026-12-30T08:00" },
    });
    await user.click(screen.getByRole("button", { name: "Apply filters" }));
    await waitFor(() =>
      expect(api.sent(list).at(-1)!.params).toEqual({
        status: "rejected",
        outletId: secondOutletId,
        fulfilment: "takeaway",
        paymentMethod: "cod",
        reference: "food-7k3m",
        from: new Date(2026, 11, 30, 8, 0).toISOString(),
        to: undefined,
        page: 1,
        pageSize: 20,
      }),
    );
    expect(router.state.location.search).toContain("view=rejected");
    await user.click(screen.getByRole("button", { name: "Clear" }));
    await waitFor(() => expect(api.sent(list).at(-1)!.params.reference).toBeUndefined());
  });

  it("does not send a reference that cannot exist", async () => {
    const { api, user } = open(path, { ...member(), [list]: orderPage([]) });
    expect(await screen.findByText("No open orders")).toBeVisible();
    await user.type(screen.getByLabelText("Order reference"), "O'Brien");
    await user.click(screen.getByRole("button", { name: "Apply filters" }));
    expect(await screen.findByText(/Enter the reference or its beginning/)).toBeVisible();
    expect(api.sent(list)).toHaveLength(1);
  });

  it("shows kitchen staff no customer, no payment and no such filter", async () => {
    open(path, {
      ...member("kitchen_staff"),
      [list]: orderPage([
        summary({
          customerName: null,
          paymentMethod: null,
          paymentStatus: null,
          paymentInReview: null,
          totalMinor: null,
        }),
      ]),
    });
    const card = within(await screen.findByRole("listitem", { name: /FOOD-7K3MQ9XT2B/ }));
    for (const label of ["Customer", "Payment", "Total"])
      expect(card.queryByText(label)).toBeNull();
    expect(screen.queryByRole("combobox", { name: "Payment" })).toBeNull();
  });

  it("finds new orders by itself, and says so when it cannot", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const { api } = open(path, { ...member(), [list]: orderPage([]) });
      expect(await screen.findByText("No open orders")).toBeVisible();
      api.routes[list] = orderPage([summary()]);
      await act(() => vi.advanceTimersByTimeAsync(15_000));
      expect(await screen.findByRole("listitem", { name: /FOOD-7K3MQ9XT2B/ })).toBeVisible();
      api.routes[list] = noAnswer;
      await act(() => vi.advanceTimersByTimeAsync(15_000));
      expect(await screen.findByText(/could not be read again/)).toBeVisible();
      expect(screen.getByRole("listitem", { name: /FOOD-7K3MQ9XT2B/ })).toBeVisible();
      // The access has ended: nothing of it stays on the screen.
      api.routes[list] = new Refusal(404, "business_not_found");
      await act(() => vi.advanceTimersByTimeAsync(15_000));
      await waitFor(() => expect(screen.queryByRole("listitem", { name: /FOOD-7K/ })).toBeNull());
      expect(screen.getByText(/you have no access to it/)).toBeVisible();
    } finally {
      vi.useRealTimers();
    }
  });

  it("never asks for the orders of a business of somebody else", async () => {
    const { api } = open(`${path}?business=${otherBusinessId}`, member());
    expect(await screen.findByText("This business is not available to you.")).toBeVisible();
    expect(api.requests.filter(({ path: sent }) => sent.endsWith("/orders"))).toEqual([]);
  });

  it("lets a failed list be loaded again", async () => {
    const { api, user } = open(path, { ...member(), [list]: new Refusal(500) });
    const retry = await screen.findByRole("button", { name: "Try again" });
    api.routes[list] = orderPage([summary()]);
    await user.click(retry);
    expect(await screen.findByRole("listitem", { name: /FOOD-7K3MQ9XT2B/ })).toBeVisible();
  });
});

describe("one order", () => {
  it("shows what was ordered, for whom, how it is paid and what has happened", async () => {
    open(orderPath, { [`GET ${orderUrl}`]: foodOrder() });
    expect(
      await screen.findByRole("heading", { level: 1, name: "Order FOOD-7K3MQ9XT2B" }),
    ).toBeVisible();
    for (const text of [
      "2 × Thali (Full)",
      "Bread: Naan",
      "Extras: Curd",
      "₹320.05 each",
      "₹640.10",
      "3 × Samosa",
      "Cash on delivery",
      "₹35",
      "₹735.10",
      "Test Customer",
      "+910000000009",
      "Received",
    ])
      expect(screen.getByText(text)).toBeVisible();
    expect(screen.getByText(/2 Test Lane/)).toHaveTextContent("2 Test Lane Pune, MH 411004 IN");
    expect(screen.getByText(/Waiting for an answer until/)).toBeVisible();
    expect(screen.queryByText(/not paid/i)).toBeNull();
  });

  it("shows kitchen staff neither customer nor money, and only the steps of the kitchen", async () => {
    open(orderPath, {
      [`GET ${orderUrl}`]: forKitchenStaff(
        foodOrder({ status: "accepted", acceptBefore: null, steps: ["start_preparing"] }),
      ),
    });
    const steps = within(await screen.findByRole("region", { name: "Next steps" }));
    expect(steps.getAllByRole("button").map((button) => button.textContent)).toEqual([
      "Start preparing",
    ]);
    expect(screen.queryByRole("heading", { name: /Customer|Payment/ })).toBeNull();
    expect(screen.queryByText(/₹/)).toBeNull();
  });

  it("carries out one step with the version that is shown, and shows the result", async () => {
    let order = foodOrder();
    const { api, user } = open(orderPath, {
      [`GET ${orderUrl}`]: () => order,
      [`POST ${orderUrl}/accept`]: () =>
        (order = foodOrder({
          status: "accepted",
          acceptBefore: null,
          steps: ["start_preparing", "cancel"],
          version: "r1-2",
        })),
    });
    await user.click(await screen.findByRole("button", { name: "Accept" }));
    expect(await screen.findByText("Order FOOD-7K3MQ9XT2B was accepted.")).toBeVisible();
    expect(api.changes()).toMatchObject([{ path: `${orderUrl}/accept`, ifMatch: '"r1-1"' }]);
    expect(api.changes()[0]!.body).toBeUndefined();
    expect(await screen.findByRole("button", { name: "Start preparing" })).toBeEnabled();
    expect(screen.queryByRole("button", { name: "Accept" })).toBeNull();
    expect(screen.queryByText(/Waiting for an answer/)).toBeNull();
  });

  it.each([
    ["ready_for_pickup", "Ready for pickup", "ready-for-pickup"],
    ["ready_for_dispatch", "Ready for dispatch", "ready-for-dispatch"],
    ["start_preparing", "Start preparing", "start-preparing"],
  ] as const)("sends %s to its own address", async (step, label, address) => {
    const { api, user } = open(orderPath, {
      [`GET ${orderUrl}`]: foodOrder({ status: "preparing", acceptBefore: null, steps: [step] }),
      [`POST ${orderUrl}/${address}`]: foodOrder(),
    });
    await user.click(await screen.findByRole("button", { name: label }));
    await waitFor(() => expect(api.changes()).toHaveLength(1));
    expect(api.unexpected).toEqual([]);
  });

  it("asks for a reason before it rejects, and for a note if it is Other", async () => {
    const { api, user } = open(orderPath, {
      [`GET ${orderUrl}`]: foodOrder(),
      [`POST ${orderUrl}/reject`]: foodOrder({ status: "rejected", steps: [] }),
    });
    await user.click(await screen.findByRole("button", { name: "Reject" }));
    const dialog = within(await screen.findByRole("dialog"));
    expect(
      dialog.getByText(/The customer sees in the app that the order was not accepted/),
    ).toBeVisible();
    await user.click(dialog.getByRole("button", { name: "Reject order" }));
    expect(await dialog.findByText("Choose a reason.")).toBeVisible();
    await user.click(dialog.getByRole("combobox", { name: /Reason/ }));
    await user.click(await screen.findByRole("option", { name: "Other" }));
    await user.click(dialog.getByRole("button", { name: "Reject order" }));
    expect(await dialog.findByText('The reason "Other" needs a note.')).toBeVisible();
    expect(api.changes()).toEqual([]);
    await user.type(dialog.getByLabelText(/Internal note/), " The oven is broken ");
    await user.click(dialog.getByRole("button", { name: "Reject order" }));
    await waitFor(() => expect(api.changes()).toHaveLength(1));
    expect(api.changes()[0]).toMatchObject({
      path: `${orderUrl}/reject`,
      body: { reason: "other", note: "The oven is broken" },
      ifMatch: '"r1-1"',
    });
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  });

  it("asks before it completes, and says that cash is not recorded", async () => {
    const { api, user } = open(orderPath, {
      [`GET ${orderUrl}`]: foodOrder({
        status: "dispatched",
        acceptBefore: null,
        steps: ["complete", "cancel"],
      }),
      [`POST ${orderUrl}/complete`]: foodOrder({ status: "completed", steps: [] }),
    });
    await user.click(await screen.findByRole("button", { name: "Complete" }));
    const dialog = within(await screen.findByRole("dialog"));
    expect(dialog.getByText(/Cash is not recorded here/)).toBeVisible();
    expect(dialog.queryByRole("combobox", { name: /Reason/ })).toBeNull();
    await user.click(dialog.getByRole("button", { name: "Complete order" }));
    await waitFor(() =>
      expect(api.changes()).toMatchObject([{ path: `${orderUrl}/complete`, body: {} }]),
    );
  });

  it("says that Dharma looks at the payment of a paid order that is cancelled", async () => {
    const paid = {
      ...foodOrder().payment!,
      method: "online" as const,
      status: "succeeded" as const,
    };
    const { user } = open(orderPath, {
      [`GET ${orderUrl}`]: foodOrder({
        status: "accepted",
        acceptBefore: null,
        steps: ["cancel"],
        payment: paid,
      }),
    });
    await user.click(await screen.findByRole("button", { name: "Cancel order" }));
    const dialog = within(await screen.findByRole("dialog"));
    expect(dialog.getByText(/Dharma will look at the payment/)).toBeVisible();
    expect(dialog.queryByText(/refund/i)).toBeNull();
  });

  it("keeps the version of an open dialog, and explains that somebody else was faster", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const { api } = open(orderPath, {
        [`GET ${orderUrl}`]: foodOrder(),
        [`POST ${orderUrl}/reject`]: new Refusal(412, "version_mismatch"),
      });
      const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
      await user.click(await screen.findByRole("button", { name: "Reject" }));
      const dialog = within(await screen.findByRole("dialog"));
      // Meanwhile somebody accepts it, and this page notices.
      api.routes[`GET ${orderUrl}`] = foodOrder({
        status: "accepted",
        acceptBefore: null,
        version: "r1-2",
        steps: ["start_preparing"],
      });
      await act(() => vi.advanceTimersByTimeAsync(15_000));
      await user.click(dialog.getByRole("combobox", { name: /Reason/ }));
      await user.click(await screen.findByRole("option", { name: "Too busy" }));
      await user.click(dialog.getByRole("button", { name: "Reject order" }));
      expect(await dialog.findByText(/Somebody else changed this/)).toBeVisible();
      expect(api.changes()[0]!.ifMatch).toBe('"r1-1"');
      expect(dialog.getByRole("button", { name: "Reject order" })).toBeDisabled();
      await user.click(dialog.getByRole("button", { name: "Show the latest" }));
      expect(await screen.findByRole("button", { name: "Start preparing" })).toBeEnabled();
    } finally {
      vi.useRealTimers();
    }
  });

  it.each([
    [new Refusal(412, "version_mismatch"), /Somebody else changed this order first/],
    [new Refusal(409, "food_order_accept_too_late"), /The time to accept this order is over/],
    [new Refusal(409, "outlet_not_operating"), /You can still reject the order/],
    [new Refusal(403, "permission_denied"), /Your role in this business does not allow this/],
    [new Refusal(429, "too_many_requests"), /Too many attempts/],
    [new Refusal(500), /not known whether this was saved/],
    [new Refusal(503, "food_outcome_unknown"), /not known whether this was saved/],
    [noAnswer, /not known whether this was saved/],
  ])("explains a step that fails and reads the order again (%#)", async (answer, text) => {
    const { api, user } = open(orderPath, {
      [`GET ${orderUrl}`]: foodOrder(),
      [`POST ${orderUrl}/accept`]: () => {
        api.routes[`GET ${orderUrl}`] = foodOrder({
          status: "expired",
          acceptBefore: null,
          endReason: "not_accepted_in_time",
          steps: [],
          version: "r1-2",
        });
        return answer;
      },
    });
    await user.click(await screen.findByRole("button", { name: "Accept" }));
    expect(await screen.findByText(text)).toBeVisible();
    expect(await screen.findByText("Not accepted in time")).toBeVisible();
    expect(screen.queryByRole("region", { name: "Next steps" })).toBeNull();
    expect(api.changes()).toHaveLength(1);
  });

  it("hides customer details after the end, and tells who did what", async () => {
    open(orderPath, {
      [`GET ${orderUrl}`]: foodOrder({
        status: "cancelled",
        acceptBefore: null,
        endReason: "cannot_fulfil",
        customer: null,
        steps: [],
        events: [
          foodOrder().events[0]!,
          {
            status: "accepted",
            at: "2026-12-30T09:56:00Z",
            actor: "partner",
            actorUserId: null,
            reason: null,
            note: null,
          },
          {
            status: "cancelled",
            at: "2026-12-30T09:58:00Z",
            actor: "partner",
            actorUserId: null,
            reason: "cannot_fulfil",
            note: "No gas",
          },
        ],
      }),
    });
    expect(await screen.findByText(/hidden 24 hours after the end/)).toBeVisible();
    const history = within(screen.getByRole("list", { name: "What has happened" }));
    expect(history.getAllByRole("listitem").map((entry) => entry.textContent)).toEqual([
      expect.stringMatching(/^Received.* · Customer$/),
      expect.stringMatching(/^Accepted.* · Outlet$/),
      expect.stringMatching(/^Cancelled.* · Outlet · The order cannot be fulfilledNote: No gas$/),
    ]);
  });

  it("answers an order of somebody else like one that does not exist", async () => {
    open(orderPath, { [`GET ${orderUrl}`]: new Refusal(404, "food_order_not_found") });
    expect(await screen.findByText("Order not available")).toBeVisible();
  });
});

describe("the kitchen", () => {
  const path = "/partner/food/kitchen";

  it("shows three columns with dishes, sizes and add-ons, and nothing about customer or money", async () => {
    const { api } = open(path, {
      ...member("kitchen_staff"),
      [kitchen]: board([
        kitchenOrder({ steps: [] }),
        kitchenOrder({
          id: "p",
          reference: "FOOD-PREPARING1",
          status: "preparing",
          acceptBefore: null,
          steps: ["ready_for_dispatch"],
        }),
        kitchenOrder({
          id: "r",
          reference: "FOOD-READY00001",
          status: "ready_for_pickup",
          fulfilment: "takeaway",
          acceptBefore: null,
          steps: [],
        }),
      ]),
    });
    const fresh = within(await screen.findByRole("region", { name: "New and accepted (1)" }));
    expect(fresh.getByText("2 × Thali (Full)")).toBeVisible();
    expect(fresh.getByText("With Naan, Curd")).toBeVisible();
    expect(fresh.getByText("3 × Samosa")).toBeVisible();
    expect(fresh.getByText(/Waiting for/)).toHaveTextContent("Waiting for 5 min");
    expect(fresh.queryByRole("button")).toBeNull();
    expect(
      within(screen.getByRole("region", { name: "Preparing (1)" })).getByRole("button", {
        name: "Ready for dispatch: order FOOD-PREPARING1",
      }),
    ).toBeEnabled();
    expect(
      within(screen.getByRole("region", { name: "Ready (1)" })).getByText("Takeaway"),
    ).toBeVisible();
    expect(screen.queryByText(/₹|Test Customer|Cash|\+91/)).toBeNull();
    expect(api.unexpected).toEqual([]);
  });

  it("moves an order with one tap, and offers what needs a reason only on its own page", async () => {
    let status: "placed" | "accepted" = "placed";
    const { api, user } = open(path, {
      ...member(),
      [kitchen]: () =>
        board([
          status === "placed"
            ? kitchenOrder()
            : kitchenOrder({
                status,
                acceptBefore: null,
                version: "r1-2",
                steps: ["start_preparing", "cancel"],
              }),
        ]),
      [`POST ${orderUrl}/accept`]: () => {
        status = "accepted";
        return foodOrder();
      },
    });
    await user.click(await screen.findByRole("button", { name: "Accept: order FOOD-7K3MQ9XT2B" }));
    expect(await screen.findByRole("button", { name: /^Start preparing/ })).toBeEnabled();
    expect(screen.queryByRole("button", { name: /Reject|Cancel/ })).toBeNull();
    expect(screen.getByRole("link", { name: "Open order FOOD-7K3MQ9XT2B" })).toHaveAttribute(
      "href",
      orderPath,
    );
    expect(api.changes()).toMatchObject([{ path: `${orderUrl}/accept`, ifMatch: '"r1-1"' }]);
  });

  it("names the order whose step failed", async () => {
    const { user } = open(path, {
      ...member(),
      [kitchen]: board([kitchenOrder()]),
      [`POST ${orderUrl}/accept`]: new Refusal(412, "version_mismatch"),
    });
    await user.click(await screen.findByRole("button", { name: /^Accept/ }));
    expect(await screen.findByText(/Order FOOD-7K3MQ9XT2B: Somebody else changed/)).toBeVisible();
  });

  it("switches between the assigned outlets, and never asks for another one", async () => {
    const second = `GET /partner/food/outlets/${secondOutletId}/kitchen`;
    const { api, user, router } = open(`${path}?outlet=99999999-9999-4999-8999-999999999999`, {
      ...member("kitchen_staff"),
      [kitchen]: board([]),
      [second]: board([kitchenOrder({ steps: [] })]),
    });
    await user.click(await screen.findByRole("combobox", { name: "Outlet" }));
    await user.click(await screen.findByRole("option", { name: "Garden Lane" }));
    expect(await screen.findByText("FOOD-7K3MQ9XT2B")).toBeVisible();
    expect(router.state.location.search).toBe(`?business=${businessId}&outlet=${secondOutletId}`);
    expect(new Set(api.requests.map(({ path: sent }) => sent))).toEqual(
      new Set([businesses, outlets, kitchen, second].map((key) => key.replace("GET ", ""))),
    );
  });

  it("says that the board is not complete, and that nobody has an outlet", async () => {
    const { api } = open(path, {
      ...member(),
      [kitchen]: board([kitchenOrder()], { isComplete: false }),
    });
    expect(await screen.findByText(/Only the oldest 1 orders/)).toBeVisible();
    expect(api.unexpected).toEqual([]);
  });

  it("explains that no outlet is assigned", async () => {
    open(path, { ...member("kitchen_staff"), [outlets]: [] });
    expect(await screen.findByText("No outlet is assigned to you.")).toBeVisible();
  });
});

describe("the view of administrators", () => {
  const adminOrder = `GET /admin/food/orders/${orderId}`;

  it("lists the orders of one business without names, and cannot change anything", async () => {
    const { api, user } = open(
      `/food/orders?businessId=${businessId}`,
      {
        "GET /admin/food/orders": orderPage([summary({ customerName: null })]),
        [adminOrder]: foodOrder({
          steps: [],
          events: [{ ...foodOrder().events[0]!, actorUserId: "account-1" }],
        }),
      },
      asAdmin,
    );
    const card = within(await screen.findByRole("listitem", { name: /FOOD-7K3MQ9XT2B/ }));
    expect(card.queryByText("Customer")).toBeNull();
    expect(screen.queryByRole("combobox", { name: "Outlet" })).toBeNull();
    expect(api.sent("GET /admin/food/orders")[0]!.params).toMatchObject({ businessId });
    await user.click(card.getByRole("link", { name: "FOOD-7K3MQ9XT2B" }));
    expect(await screen.findByText("Account account-1")).toBeVisible();
    expect(screen.queryByRole("region", { name: "Next steps" })).toBeNull();
    // Back to the same selection.
    expect(
      within(screen.getByRole("navigation", { name: /breadcrumb/i })).getByRole("link", {
        name: "Orders",
      }),
    ).toHaveAttribute("href", `/food/orders?businessId=${businessId}`);
    expect(api.unexpected).toEqual([]);
  });
});
