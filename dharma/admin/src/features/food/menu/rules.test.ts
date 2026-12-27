import { formatPaise, maxPriceMinor, parseRupees, toRupeesText } from "./money";
import {
  hasDishToPublish,
  itemSchema,
  type ItemValues,
  menuLimits,
  obstacleOf,
  toFormPath,
  toItemInput,
  toItemValues,
} from "./rules";
import { dish, mains, menu, sized, starters } from "./testData";

describe("money", () => {
  it.each([
    ["240", 24000],
    ["240.5", 24050],
    ["1.15", 115],
    ["4.35", 435],
    ["₹ 1,00,000", 10_000_000],
    ["0", 0],
    [" 0.07 ", 7],
  ])("reads %s exactly", (text, minor) => expect(parseRupees(text)).toBe(minor));

  it.each(["", "abc", "-5", "1.234", "1e3", ".5", "5.", "١٢"])("refuses %j", (text) =>
    expect(parseRupees(text)).toBeNull(),
  );

  it("gives back every amount that it wrote", () => {
    for (let minor = 0; minor <= 20_000; minor++) {
      if (parseRupees(toRupeesText(minor)) !== minor) expect.fail(`${minor} paise`);
    }
    expect(parseRupees(toRupeesText(maxPriceMinor))).toBe(maxPriceMinor);
  });

  it("writes amounts as in India", () => {
    expect([formatPaise(10_000_000), formatPaise(24050), formatPaise(5), formatPaise(0)]).toEqual([
      "₹1,00,000",
      "₹240.50",
      "₹0.05",
      "₹0",
    ]);
  });
});

const row = (name: string, price: string, key = "") => ({ key, name, price });
const values = (over: Partial<ItemValues> = {}): ItemValues => ({
  ...toItemValues(undefined, starters.id),
  name: "Dal",
  price: "120",
  vegetarianConfirmed: true,
  ...over,
});
const group = (over: Partial<ItemValues["addOnGroups"][number]> = {}) => ({
  key: "",
  name: "Dips",
  minChoices: "0",
  maxChoices: "1",
  addOns: [row("Raita", "0")],
  ...over,
});
const problems = (over: Partial<ItemValues>) =>
  itemSchema.safeParse(values(over)).error?.issues.map((issue) => issue.path.join(".")) ?? [];

describe("dish form", () => {
  it("accepts one price, or sizes with a price each", () => {
    expect(problems({})).toEqual([]);
    expect(problems({ pricing: "sizes", variants: [row("Half", "1"), row("Full", "2")] })).toEqual(
      [],
    );
  });

  it.each(["", "0", "0.00", "100000.01", "12.345", "free"])("refuses the price %j", (price) => {
    expect(problems({ price })).toEqual(["price"]);
    expect(problems({ pricing: "sizes", variants: [row("Half", price)] })).toEqual([
      "variants.0.price",
    ]);
  });

  it("names every mistake at once", () => {
    expect(problems({ name: " ", price: "0", vegetarianConfirmed: false, categoryId: "" })).toEqual(
      expect.arrayContaining(["name", "price", "vegetarianConfirmed", "categoryId"]),
    );
  });

  it("wants 1 to 10 sizes with different names", () => {
    const many = (count: number) => Array.from({ length: count }, (_, i) => row(`S${i}`, "1"));
    expect(problems({ pricing: "sizes", variants: [] })).toEqual(["variants"]);
    expect(problems({ pricing: "sizes", variants: many(menuLimits.variants) })).toEqual([]);
    expect(problems({ pricing: "sizes", variants: many(menuLimits.variants + 1) })).toEqual([
      "variants",
    ]);
    expect(
      problems({ pricing: "sizes", variants: [row("Half", "1"), row(" half ", "2")] }),
    ).toEqual(["variants.1.name"]);
  });

  it("checks add-ons: free ones are fine, impossible choices are not", () => {
    expect(problems({ addOnGroups: [group()] })).toEqual([]);
    const of = (over: Parameters<typeof group>[0]) => problems({ addOnGroups: [group(over)] });
    expect(of({ maxChoices: "2" })).toEqual(["addOnGroups.0.maxChoices"]);
    expect(of({ minChoices: "2" })).toEqual(["addOnGroups.0.minChoices"]);
    expect(of({ maxChoices: "0" })).toEqual(["addOnGroups.0.maxChoices"]);
    expect(of({ minChoices: "-1" })).toContain("addOnGroups.0.minChoices");
    expect(of({ addOns: [] })).toContain("addOnGroups.0.addOns");
    expect(of({ maxChoices: "2", addOns: [row("Raita", "0"), row("RAITA", "5")] })).toEqual([
      "addOnGroups.0.addOns.1.name",
    ]);
    expect(problems({ addOnGroups: [group(), group()] })).toEqual(["addOnGroups.1.name"]);
  });

  it("sends one kind of price only, in paise, and the ids of what existed", () => {
    const input = toItemInput({
      ...toItemValues(sized(), starters.id),
      price: "99",
      vegetarianConfirmed: true,
    });
    expect(input).toMatchObject({
      priceMinor: null,
      variants: [
        { id: "size-1", name: "Half", priceMinor: 15000 },
        { id: "size-2", name: "Full", priceMinor: 25000 },
      ],
      addOnGroups: [
        {
          id: "group-1",
          addOns: [
            { id: "add-1", priceMinor: 0 },
            { id: "add-2", priceMinor: 2000 },
          ],
        },
      ],
    });
    const single = toItemInput(values({ variants: [row("Half", "x")] }));
    expect(single).toMatchObject({ priceMinor: 12000, variants: [] });
  });

  it("never fills in the confirmation", () => {
    expect(toItemValues(dish(), "").vegetarianConfirmed).toBe(false);
  });

  it("finds the field that the server means", () => {
    expect(toFormPath("addOnGroups[0].addOns[12].priceMinor")).toBe(
      "addOnGroups.0.addOns.12.price",
    );
    expect(toFormPath("name")).toBe("name");
  });
});

describe("what customers could order", () => {
  it("names the obstacle", () => {
    const of = (over: Parameters<typeof sized>[0]) =>
      obstacleOf(sized({ isOrderable: false, ...over }));
    const [first, second] = sized().variants;
    const [dips] = sized().addOnGroups;
    expect(obstacleOf(sized())).toBeNull();
    expect(of({ isActive: false, isSoldOut: true })).toBe("Inactive");
    expect(of({ isSoldOut: true })).toBe("Sold out");
    expect(of({ variants: [{ ...first!, isSoldOut: true }, second!] })).toBe("All sizes sold out");
    expect(of({ addOnGroups: [{ ...dips!, canBeSatisfied: false }] })).toBe(
      "Not enough choices left in “Dips”",
    );
  });

  it("needs an active dish in an active category to publish", () => {
    expect(hasDishToPublish(menu())).toBe(true);
    expect(hasDishToPublish(menu({ items: [dish({ isActive: false })] }))).toBe(false);
    expect(hasDishToPublish(menu({ categories: [{ ...starters, isActive: false }, mains] }))).toBe(
      false,
    );
  });
});
