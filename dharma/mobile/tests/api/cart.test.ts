import { acceptCartItemPrice } from "../../src/api/cart";

const mockPut = jest.fn();
jest.mock("../../src/api/client", () => ({ __esModule: true, default: { put: (...args: unknown[]) => mockPut(...args) } }));

it("sends exactly the price that the customer accepts, and returns the cart", async () => {
  mockPut.mockResolvedValue({ data: { id: "cart-1" } });
  await expect(acceptCartItemPrice("item-1", 120.1)).resolves.toEqual({ id: "cart-1" });
  expect(mockPut.mock.calls).toEqual([["/cart/items/item-1/accepted-price", { unitPrice: 120.1 }]]);
});
