import { emptyFilters, readListState, timeProblems, toListQuery, writeListState } from "./filters";
import { paymentText } from "./labels";
import {
  cancellationReasons,
  elapsed,
  orderEndSchema,
  orderStatuses,
  orderViews,
  referenceProblem,
  rejectionReasons,
  statusesOf,
  timeLeft,
} from "./rules";

const read = (address: string) => readListState(new URLSearchParams(address));

describe("time", () => {
  it.each([
    [600_000, "10 min left"],
    [599_000, "9 min left"],
    [60_000, "1 min left"],
    [59_001, "1 min left"],
    [59_000, "59 s left"],
    [1, "1 s left"],
    [0, "Time is over"],
    [-5_000, "Time is over"],
  ])("says how much is left of %d ms", (left, text) => expect(timeLeft(left)).toBe(text));

  it.each([
    [-1, "0 min"],
    [59_999, "0 min"],
    [3_599_999, "59 min"],
    [3_660_000, "1 h 1 min"],
    [90_000_000, "1 d"],
  ])("says how long %d ms are", (passed, text) => expect(elapsed(passed)).toBe(text));
});

describe("reasons", () => {
  const codes = (list: { value: string }[]) => list.map(({ value }) => value);

  it("offers the reasons of the server that fit the order", () => {
    expect(codes(rejectionReasons("delivery"))).toEqual([
      "too_busy",
      "item_unavailable",
      "closing_soon",
      "cannot_deliver",
      "other",
    ]);
    expect(codes(rejectionReasons("takeaway"))).not.toContain("cannot_deliver");
    expect(codes(cancellationReasons("takeaway"))).toEqual([
      "customer_request",
      "customer_unreachable",
      "not_collected",
      "cannot_fulfil",
      "other",
    ]);
    expect(codes(cancellationReasons("delivery"))).not.toContain("not_collected");
  });

  it("needs a reason, and a note for Other", () => {
    expect(orderEndSchema.safeParse({ reason: "", note: "" }).success).toBe(false);
    expect(orderEndSchema.safeParse({ reason: "too_busy", note: "" }).success).toBe(true);
    expect(orderEndSchema.safeParse({ reason: "other", note: "  " }).success).toBe(false);
    expect(orderEndSchema.safeParse({ reason: "other", note: "x".repeat(300) }).success).toBe(true);
    expect(orderEndSchema.safeParse({ reason: "other", note: "x".repeat(301) }).success).toBe(
      false,
    );
  });
});

describe("payment", () => {
  it("says how cash is paid, and never that it was", () => {
    expect(paymentText("cod", "pending", "delivery")).toBe("Cash on delivery");
    expect(paymentText("cod", "pending", "takeaway")).toBe("Cash at pickup");
    expect(paymentText("online", "succeeded", "delivery")).toBe("Online: paid");
  });
});

describe("the address of the list", () => {
  it("shows open orders unless another state is chosen", () => {
    expect(read("")).toEqual({ ...emptyFilters, view: "open", page: 1, pageSize: 20 });
    expect(toListQuery(read("")).status).toBe(
      "placed,accepted,preparing,ready_for_pickup,ready_for_dispatch,dispatched",
    );
    expect(toListQuery(read("view=rejected")).status).toBe("rejected");
    expect(toListQuery(read("view=all")).status).toBeUndefined();
    expect(orderViews.map(({ label }) => label)).toEqual([
      "Open",
      "New",
      "Accepted",
      "Preparing",
      "Ready for pickup",
      "Ready for dispatch",
      "Dispatched",
      "Completed",
      "Rejected",
      "Expired",
      "Cancelled",
      "All",
    ]);
    expect(statusesOf("all")).toEqual(orderStatuses);
  });

  it("ignores what is not valid instead of sending it", () => {
    expect(
      read(
        "view=paid&outlet=1&fulfilment=dine_in&payment=card&reference=I'%20OR&from=2026-02-31T10:00&to=x&page=0&pageSize=7",
      ),
    ).toEqual(read(""));
  });

  it("survives being written and read, and keeps the business", () => {
    const address =
      "business=b&view=completed&outlet=33333333-3333-4333-8333-333333333333&fulfilment=takeaway&payment=cod&reference=FOOD-7K&from=2026-12-30T08%3A00&to=2026-12-30T09%3A30&page=3&pageSize=50";
    const params = new URLSearchParams(address);
    expect(writeListState(params, readListState(params)).toString()).toBe(address);
    const query = toListQuery(readListState(params));
    expect(new Date(query.to!).getTime() - new Date(query.from!).getTime()).toBe(91 * 60_000);
  });

  it("explains impossible times and references", () => {
    expect(timeProblems("2026-12-30T10:00", "2026-12-30T09:59").to).toMatch(/before the start/);
    expect(timeProblems("2026-12-30T10:00", "2026-12-30T10:00")).toEqual({});
    expect(referenceProblem("food-7k3m")).toBeUndefined();
    expect(referenceProblem("FOOD-ILOU")).toMatch(/reference/);
  });
});
