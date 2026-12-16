import { describeProducts } from "./format";

describe("describeProducts", () => {
  it.each([
    [0, "products"],
    [1, "1 product"],
    [42, "42 products"],
  ])("reads naturally inside a sentence for %i", (count, text) => {
    expect(describeProducts(count)).toBe(text);
  });
});
