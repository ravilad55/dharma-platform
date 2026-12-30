import type { FoodAddOnGroup } from "../../src/api/food";
import { currentChoices, missingChoices, noChoices, previewPrice, toggleAddOn } from "../../src/features/food/dishChoices";
import { foodImageUri } from "../../src/features/food/FoodImage";
import { addOnPriceText, cardServices, clockText, closureText, deliveryText, dishPriceText, groupRuleText, openingText, takeawayText, weekText } from "../../src/features/food/foodText";
import { isPin } from "../../src/features/food/pinStore";
import { limitSearch, problemOf } from "../../src/features/food/useFood";
import { formatMinor } from "../../src/utils/money";
import { dish, dishDetails, outletCard, picture, RESTAURANT, THALI } from "./foodKit";

jest.mock("expo-router", () => jest.requireActual("./mocks").routerModule);
jest.mock("expo-secure-store", () => jest.requireActual("./mocks").secureStoreModule);
jest.mock("../../src/features/samagri/productImages", () => ({ getLocalProductImage: () => undefined }));

const size = (id: string, priceMinor: number, isSoldOut = false) => ({ id, name: id, priceMinor, isSoldOut });

describe("Money of the food API", () => {
  it.each([[0, "₹0"], [5, "₹0.05"], [24950, "₹249.50"], [9000, "₹90"], [10000000, "₹1,00,000"], [123456789, "₹12,34,567.89"]])("shows %i paise as %s", (minor, text) => {
    expect(formatMinor(minor)).toBe(text);
  });

  it("names the lowest available size, and all of them only if everything is sold out", () => {
    expect(dishPriceText(dish(), "INR")).toBe("₹90");
    expect(dishPriceText(dish({ priceMinor: null, sizes: [size("s", 12000), size("l", 18000)] }), "INR")).toBe("From ₹120");
    expect(dishPriceText(dish({ priceMinor: null, sizes: [size("s", 12000, true), size("l", 18000)] }), "INR")).toBe("₹180");
    expect(dishPriceText(dish({ priceMinor: null, sizes: [size("s", 12000, true), size("l", 18000, true)] }), "INR")).toBe("From ₹120");
    expect(addOnPriceText(0, "INR")).toBe("Free");
    expect(addOnPriceText(2000, "INR")).toBe("+ ₹20");
  });
});

describe("PIN code and search text", () => {
  it.each(["560001", "110011"])("accepts %s", (pin) => expect(isPin(pin)).toBe(true));
  it.each(["", "012345", "56000", "5600011", "56000a", "५६०००१", " 560001", null, undefined])("refuses %p", (pin) => expect(isPin(pin)).toBe(false));

  it("never sends more than the server accepts, nor half a character", () => {
    expect(limitSearch("a".repeat(150))).toHaveLength(100);
    const cut = limitSearch(`${"a".repeat(99)}🍛`);
    expect(cut).toBe("a".repeat(99));
    expect(() => encodeURIComponent(cut)).not.toThrow();
  });
});

describe("What customers are told about takeaway and delivery", () => {
  it("has words for every state, and says that an outlet delivers only for a known PIN code", () => {
    const states = ["available", "pin_required", "pin_not_served", "not_offered", "closed", "not_taking_orders", "sold_out", "something_new"];
    expect(states.map((state) => deliveryText(state, "560001").text)).toEqual(["Delivers to 560001", "Add your PIN code to check delivery", "Does not deliver to 560001", "Delivery not available", "Delivery closed now", "Delivery temporarily unavailable", "All dishes currently sold out", "Delivery temporarily unavailable"]);
    for (const state of states) expect(deliveryText(state, null).text).not.toMatch(/^Delivers/);
    expect(states.map((state) => takeawayText(state).text)).toEqual(["Takeaway available", "Takeaway temporarily unavailable", "Takeaway temporarily unavailable", "Takeaway not available", "Takeaway closed now", "Takeaway temporarily unavailable", "All dishes currently sold out", "Takeaway temporarily unavailable"]);
  });

  it("shortens them on a card", () => {
    const texts = (delivery: string, takeaway: string, dineIn = true) => cardServices(outletCard({ delivery, takeaway, services: { dineIn, takeaway: true, delivery: true } }), "560001").map(({ text }) => text);
    expect(texts("available", "available")).toEqual(["Delivers to 560001", "Takeaway available"]);
    expect(texts("pin_not_served", "not_offered")).toEqual(["Does not deliver to 560001"]);
    expect(texts("closed", "closed")).toEqual(["Offers delivery and takeaway"]);
    expect(texts("sold_out", "sold_out")).toEqual(["All dishes currently sold out"]);
    expect(texts("not_taking_orders", "not_taking_orders")).toEqual(["Temporarily unavailable"]);
    expect(texts("not_offered", "not_offered")).toEqual(["Dine-in only"]);
  });
});

describe("Opening hours", () => {
  // Monday, 21 December 2026, 23:30 in India; still 18:00 in London and 13:00 in New York.
  const now = Date.parse("2026-12-21T23:30:00+05:30");
  const open = (closesAt: string | null) => openingText({ isOpen: true, closesAt, opensAt: null }, now).text;
  const closed = (opensAt: string | null) => openingText({ isOpen: false, closesAt: null, opensAt }, now).text;

  it("uses the local time of the outlet, whatever the time zone of the phone is", () => {
    expect(open("2026-12-21T23:45:00+05:30")).toBe("Open now · until 11:45 pm");
    expect(open("2026-12-22T01:00:00+05:30")).toBe("Open now · until tomorrow, 1:00 am");
    expect(open(null)).toBe("Open now");
    expect(closed("2026-12-22T09:00:00+05:30")).toBe("Closed · opens tomorrow at 9:00 am");
    expect(closed("2026-12-25T12:00:00+05:30")).toBe("Closed · opens Friday at 12:00 pm");
    expect(closed("2027-01-04T00:00:00+05:30")).toBe("Closed · opens 4 January at 12:00 am");
    expect(closed(null)).toBe("Currently closed");
    expect(closed("nonsense")).toBe("Currently closed");
    expect(openingText({ isOpen: null, closesAt: null, opensAt: null }, now).text).toBe("Opening hours not given");
  });

  it("tells a closure without a reason, and the whole week", () => {
    expect(closureText({ from: "2026-12-20T00:00:00+05:30", until: "2026-12-23T08:00:00+05:30" }, now)).toBe("Closed until Wednesday, 8:00 am");
    expect(closureText({ from: "2026-12-24T00:00:00+05:30", until: "2026-12-30T08:00:00+05:30" }, now)).toBe("Closed from Thursday, 12:00 am, until 30 December, 8:00 am");
    const week = weekText([{ day: "monday", opensAt: "11:00", closesAt: "15:00" }, { day: "monday", opensAt: "18:00", closesAt: "01:00" }, { day: "sunday", opensAt: "00:00", closesAt: "12:30" }]);
    expect(week[0]).toEqual({ day: "Monday", text: "11:00 am – 3:00 pm, 6:00 pm – 1:00 am" });
    expect(week[1]).toEqual({ day: "Tuesday", text: "Closed" });
    expect(week[6]).toEqual({ day: "Sunday", text: "12:00 am – 12:30 pm" });
    expect(clockText("00:05")).toBe("12:05 am");
  });
});

describe("Marking sizes and add-ons to see the price", () => {
  const addOn = (id: string, priceMinor = 0, isSoldOut = false) => ({ id, name: id, priceMinor, isSoldOut });
  const group = (minChoices: number, maxChoices: number, changes: Partial<FoodAddOnGroup> = {}): FoodAddOnGroup => ({ id: "g", name: "Bread", minChoices, maxChoices, addOns: [addOn("roti"), addOn("naan", 4000), addOn("puri", 500), addOn("gone", 100, true)], ...changes });

  it("says whether a group is required, and how many can be chosen", () => {
    expect(groupRuleText(group(0, 2))).toBe("Optional · choose up to 2");
    expect(groupRuleText(group(1, 1))).toBe("Required · choose 1");
    expect(groupRuleText(group(1, 3))).toBe("Required · choose 1 to 3");
  });

  it("keeps to the maximum, replaces a single choice, and takes nothing that is sold out", () => {
    expect(toggleAddOn(group(0, 2), ["roti"], "naan")).toEqual(["roti", "naan"]);
    expect(toggleAddOn(group(0, 2), ["roti", "naan"], "puri")).toEqual(["roti", "naan"]);
    expect(toggleAddOn(group(0, 2), ["roti", "naan"], "roti")).toEqual(["naan"]);
    expect(toggleAddOn(group(0, 1), ["roti"], "naan")).toEqual(["naan"]);
    expect(toggleAddOn(group(0, 2), [], "gone")).toEqual([]);
  });

  it("adds whole paise, and names what is missing", () => {
    const details = dishDetails({ dish: dish({ priceMinor: null, sizes: [size("small", 10010), size("big", 20020)] }), addOnGroups: [group(2, 3)] });
    expect(previewPrice(details, currentChoices(details, noChoices))).toBeNull();
    expect(missingChoices(details, currentChoices(details, noChoices))).toEqual(["Choose a size", "Choose 2 more: Bread"]);
    const chosen = { sizeId: "big", addOns: { g: ["roti", "naan"] } };
    expect(previewPrice(details, chosen)).toBe(24020);
    expect(missingChoices(details, chosen)).toEqual([]);
  });

  it("forgets a choice that has been sold out or has disappeared", () => {
    const details = dishDetails({ dish: dish({ priceMinor: null, sizes: [size("small", 100, true)] }), addOnGroups: [group(0, 3)] });
    expect(currentChoices(details, { sizeId: "small", addOns: { g: ["roti", "gone", "unknown"], old: ["x"] } })).toEqual({ sizeId: null, addOns: { g: ["roti"] } });
  });
});

describe("Pictures", () => {
  it("come only from the endpoint for processed pictures, in the wanted size", () => {
    expect(foodImageUri(picture(RESTAURANT, THALI), "small")).toBe(`http://localhost:5000${picture(RESTAURANT, THALI)}&size=small`);
    expect(foodImageUri(picture(RESTAURANT, THALI), "large")).toMatch(/&size=large$/);
  });
  it.each([null, undefined, "", "https://example.com/original.jpg", "/api/v1/products/1/image?v=1", "food-items/original.jpg", `/api/v1/food/outlets/${RESTAURANT}/menu/items/${THALI}/image?v=ab&x=/../original`, `/api/v1/partner/food/outlets/${RESTAURANT}/menu/items/${THALI}/image?v=ab`])("never load %p", (url) => {
    expect(foodImageUri(url, "large")).toBeUndefined();
  });
});

describe("Failures", () => {
  const failure = (status?: number) => ({ isAxiosError: true, response: status ? { status } : undefined });
  it("are told apart by their status only", () => {
    expect([failure(404), failure(429), failure(503), failure(400), failure(), new Error("x"), null].map(problemOf)).toEqual(["missing", "busy", "failed", "failed", "offline", "offline", null]);
  });
});
