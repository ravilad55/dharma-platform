import { networkFailure, problem, timeoutFailure } from "@/features/inventory/testErrors";

import { dayProblems, readListState, toFilter, toListQuery, writeListState } from "./filters";
import { historyReasonLabel, startOfDay, statusLabel } from "./format";
import { actionsFor, classifyActionFailure, searchProblem } from "./rules";
import { shopId } from "./testData";

describe("order rules", () => {
  it.each([
    [1, ["confirm", "cancel"]],
    [2, ["start-processing", "cancel"]],
    [3, ["ready", "cancel"]],
    [4, ["dispatch", "cancel"]],
    [5, ["deliver"]],
    [6, []],
    [7, []],
    [99, []],
  ])("offers for status %i only %j", (status, actions) => {
    expect(actionsFor(status)).toEqual(actions);
  });

  it("knows which failures leave the outcome open", () => {
    for (const error of [
      networkFailure(),
      timeoutFailure(),
      problem(408, "x"),
      problem(500, "x"),
      problem(503, "order_outcome_unknown"),
      new Error("not from Axios"),
    ]) {
      expect(classifyActionFailure(error)).toBe("uncertain");
    }
    expect(classifyActionFailure(problem(409, "order_busy"))).toBe("busy");
    expect(classifyActionFailure(problem(429, "rate_limited"))).toBe("busy");
    expect(classifyActionFailure(problem(400, "order_invalid"))).toBe("invalid");
    for (const [status, code] of [
      [403, "forbidden"],
      [404, "order_not_found"],
      [409, "order_state_conflict"],
      [412, "version_mismatch"],
      [428, "precondition_required"],
    ] as const) {
      expect(classifyActionFailure(problem(status, code))).toBe("refused");
    }
  });

  it("accepts parts of order numbers and refuses other texts and phone numbers", () => {
    for (const text of ["", "DRM-0001", "1a2b", "123456789", "a".repeat(32)]) {
      expect(searchProblem(text)).toBeNull();
    }
    for (const text of ["a".repeat(33), "Meera Example", "a@b", "%"]) {
      expect(searchProblem(text)).toContain("order number");
    }
    for (const text of ["9876543210", "919876543210", "98765-43210"]) {
      expect(searchProblem(text)).toContain("phone number");
    }
  });

  it("never guesses an unknown status, and shows no free text as a reason", () => {
    expect(statusLabel(99)).toBe("Unknown status (99)");
    expect(historyReasonLabel("reservation_expired")).toBe("Not confirmed in time");
    expect(historyReasonLabel("Order created.")).toBeNull();
    expect(historyReasonLabel(null)).toBeNull();
  });
});

describe("order list state", () => {
  it("covers whole local days, the last one included", () => {
    const filter = toFilter({
      search: "",
      status: "",
      from: "2026-12-30",
      to: "2026-12-31",
      shopId: "",
    });
    expect(new Date(filter.from!)).toEqual(new Date(2026, 11, 30));
    expect(new Date(filter.to!)).toEqual(new Date(2027, 0, 1));
    expect(filter.from).toMatch(/T00:00:00[+-]\d{2}:\d{2}$/);
    expect(startOfDay("2026-02-31")).toBeNull();
  });

  it("refuses an end before the start, and allows a single day", () => {
    expect(dayProblems("2026-12-02", "2026-12-01").to).toBeDefined();
    expect(dayProblems("2026-12-01", "2026-12-01")).toEqual({});
  });

  it("ignores what is not valid in the address", () => {
    const params = new URLSearchParams(
      "search=9876543210&status=8&from=x&to=2026-13-01&shopId=1&page=-2&pageSize=7",
    );
    expect(readListState(params, true)).toEqual({
      search: "",
      status: "",
      from: "",
      to: "",
      shopId: "",
      page: 1,
      pageSize: 20,
    });
  });

  it("reads back what it wrote", () => {
    const state = {
      search: "DRM-1",
      status: "3",
      from: "2026-12-01",
      to: "2026-12-02",
      shopId,
      page: 3,
      pageSize: 50,
    } as const;
    const params = writeListState(new URLSearchParams(), state, true);
    expect(readListState(params, true)).toEqual(state);
    expect(toListQuery(state).status).toBe(3);
  });

  it("filters by shop for administrators only, and leaves an owner's chosen shop alone", () => {
    const params = new URLSearchParams({ shopId });
    const state = readListState(params, false);
    expect(state.shopId).toBe("");
    expect(writeListState(params, { ...state, page: 2 }, false).toString()).toBe(
      `shopId=${shopId}&page=2`,
    );
  });
});
