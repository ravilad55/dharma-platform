import { buildAddressLines } from "../../src/features/orders/addressFormat";
import { getOrderCreateErrorMessage, selectPreferredAddress } from "../../src/features/orders/orderReview";
import { generateIdempotencyKey } from "../../src/utils/idempotencyKey";

jest.mock("expo-crypto", () => ({
  randomUUID: jest.fn(() => "8d6e830f-2e8d-4f34-86e3-9f9c8e24b1a2"),
}));

const makeAddress = (overrides: Record<string, unknown> = {}) => ({
  id: "addr-home",
  label: "Home",
  contactName: "Ravi Sharma",
  contactPhone: "+919876543210",
  addressLine1: "Flat 101",
  addressLine2: null,
  city: "Thane",
  state: "Maharashtra",
  postalCode: "400601",
  country: "IN",
  latitude: 19.2183,
  longitude: 72.9781,
  isDefault: true,
  createdAtUtc: "2026-09-15T10:30:00Z",
  updatedAtUtc: "2026-09-15T10:30:00Z",
  ...overrides,
});

function axiosError(status: number, fields: Record<string, unknown> = {}) {
  return { isAxiosError: true, response: { status, data: {} }, ...fields };
}

describe("selectPreferredAddress", () => {
  it("preselects the default address when the customer has multiple addresses", () => {
    const addresses = [makeAddress({ id: "addr-one", isDefault: false }), makeAddress({ id: "addr-two", isDefault: true })];

    expect(selectPreferredAddress(addresses, null)?.id).toBe("addr-two");
  });

  it("uses the single saved address automatically", () => {
    const addresses = [makeAddress({ id: "only", isDefault: false })];

    expect(selectPreferredAddress(addresses, null)?.id).toBe("only");
  });

  it("honours the address chosen on the selection screen", () => {
    const addresses = [makeAddress({ id: "addr-one", isDefault: true }), makeAddress({ id: "addr-two", isDefault: false })];

    expect(selectPreferredAddress(addresses, "addr-two")?.id).toBe("addr-two");
  });

  it("falls back to the default when the chosen address no longer exists", () => {
    const addresses = [makeAddress({ id: "addr-one", isDefault: false }), makeAddress({ id: "addr-two", isDefault: true })];

    expect(selectPreferredAddress(addresses, "stale-address")?.id).toBe("addr-two");
  });

  it("returns null when the customer has no saved addresses", () => {
    expect(selectPreferredAddress([], "addr-one")).toBeNull();
  });
});

describe("getOrderCreateErrorMessage", () => {
  it("guides the user back to the cart on a 409 stale-cart conflict", () => {
    expect(getOrderCreateErrorMessage(axiosError(409))).toBe("Your cart has changed. Please review your cart again.");
  });

  it("explains a missing delivery address on 404", () => {
    expect(getOrderCreateErrorMessage(axiosError(404))).toBe(
      "The delivery address is no longer available. Please choose another address."
    );
  });

  it("asks the user to sign in again on 401", () => {
    expect(getOrderCreateErrorMessage(axiosError(401))).toBe("Your session has expired. Please sign in again.");
  });

  it("shows a retryable network message without exposing internals", () => {
    expect(
      getOrderCreateErrorMessage(axiosError(0, { message: "Network Error", code: "ERR_NETWORK" }))
    ).toBe("Unable to connect to Dharma server. Please check your network connection.");
  });

  it("shows the generic fallback for 5xx responses without leaking details", () => {
    const error = axiosError(500, { response: { status: 500, data: { detail: "secret internal stack" } } });
    expect(getOrderCreateErrorMessage(error)).toBe("We couldn't place your order. Please check the network and try again.");
  });

  it.each([500, 502, 503])("never shows the server title or detail for %i", (status) => {
    const error = axiosError(status, {
      message: "Request failed with status code " + status,
      response: { status, data: { title: "NullReferenceException", detail: "secret internal stack" } },
    });
    expect(getOrderCreateErrorMessage(error)).toBe("We couldn't place your order. Please check the network and try again.");
  });

  it.each([
    ["cart_empty", 409, "Your cart is empty. If you have just placed an order, you will find it under Orders."],
    ["insufficient_stock", 409, "Some products are not available in the quantity you want. Please change your cart."],
    ["inventory_not_configured", 409, "Some products cannot be ordered at the moment. Please remove them from your cart."],
    ["product_unavailable", 409, "A product in your cart is no longer available. Please review your cart."],
    ["cart_price_changed", 409, "A price in your cart has changed. Please review your cart."],
    ["order_busy", 409, "We couldn't place your order right now. Please try again in a moment."],
    ["order_outcome_unknown", 503, "We couldn't confirm your order. Please try again."],
    ["order_validation", 422, "This delivery address is incomplete. Please choose another address."],
    ["a_code_of_a_later_server", 409, "Your cart has changed. Please review your cart again."],
  ])("explains %s", (code, status, text) => {
    expect(getOrderCreateErrorMessage(axiosError(status, { response: { status, data: { code, title: "Generic title" } } }))).toBe(text);
  });

  it("does not show the raw client message for a 5xx without a body", () => {
    const error = axiosError(500, { message: "Request failed with status code 500", response: { status: 500 } });
    expect(getOrderCreateErrorMessage(error)).toBe("We couldn't place your order. Please check the network and try again.");
  });
});

describe("buildAddressLines", () => {
  it("puts name, street, place with PIN code and phone on one line each", () => {
    expect(buildAddressLines(makeAddress({ addressLine2: "Station Road" }))).toEqual(["Ravi Sharma", "Flat 101, Station Road", "Thane, Maharashtra 400601", "+919876543210"]);
  });

  it("names the country only if it is not India", () => {
    expect(buildAddressLines(makeAddress())).not.toContain("India");
    expect(buildAddressLines(makeAddress({ country: "NP" }))).toContain("NP");
  });

  it("skips empty optional lines", () => {
    const lines = buildAddressLines(makeAddress({ addressLine2: "  " }));
    expect(lines).toEqual(["Ravi Sharma", "Flat 101", "Thane, Maharashtra 400601", "+919876543210"]);
  });
});

describe("generateIdempotencyKey", () => {
  it("returns the cryptographically generated identifier", () => {
    expect(generateIdempotencyKey()).toBe("8d6e830f-2e8d-4f34-86e3-9f9c8e24b1a2");
  });
});