import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { PortalRole } from "@/features/auth/roles";
import { renderAsSignedIn } from "@/test/render";

import { inventoryApi } from "@/features/inventory/api";
import { detail, inventoryItem } from "@/features/inventory/testData";

import { productAdminApi, shopApi } from "./api";
import { MyShopProductsPage } from "./MyShopProductsPage";
import { paged, product } from "./testData";

vi.mock("./api", () => ({
  categoryAdminApi: {},
  productAdminApi: { list: vi.fn(), categoryOptions: vi.fn() },
  shopApi: { listAll: vi.fn(), listOwned: vi.fn() },
}));

vi.mock("@/features/inventory/api", () => ({
  inventoryApi: { get: vi.fn(), listMovements: vi.fn() },
}));

const shop = (id: string, name: string, isActive = true) => ({ id, name, isActive });

describe("MyShopProductsPage", () => {
  beforeEach(() => {
    vi.mocked(productAdminApi.list)
      .mockReset()
      .mockResolvedValue(paged([product()]));
    vi.mocked(productAdminApi.categoryOptions).mockReset().mockResolvedValue([]);
    vi.mocked(shopApi.listOwned).mockReset();
  });

  it("explains when the owner has no shop", async () => {
    vi.mocked(shopApi.listOwned).mockResolvedValue([]);
    renderAsSignedIn(<MyShopProductsPage />, [PortalRole.PoojaShop]);
    expect(await screen.findByText("No shop yet")).toBeInTheDocument();
    expect(productAdminApi.list).not.toHaveBeenCalled();
  });

  it("lists the products of the owner's shop and switches between owned shops", async () => {
    const user = userEvent.setup();
    vi.mocked(shopApi.listOwned).mockResolvedValue([
      shop("shop-1", "Lakshmi Stores"),
      shop("shop-3", "Second Store", false),
    ]);
    renderAsSignedIn(<MyShopProductsPage />, [PortalRole.PoojaShop]);

    // Two queries in sequence (owned shops, then products): allow for a loaded test runner.
    expect(
      await screen.findByText("Clay diya", { selector: "span" }, { timeout: 5000 }),
    ).toBeInTheDocument();
    expect(vi.mocked(productAdminApi.list).mock.calls[0]?.[0]).toEqual({
      kind: "shop",
      shopId: "shop-1",
    });

    await user.click(screen.getByRole("combobox", { name: "Shop" }));
    await user.click(screen.getByRole("option", { name: "Second Store" }));
    await waitFor(() =>
      expect(vi.mocked(productAdminApi.list).mock.lastCall?.[0]).toEqual({
        kind: "shop",
        shopId: "shop-3",
      }),
    );
    expect(screen.getByRole("note")).toHaveTextContent("This shop is inactive");
  });

  it("reads stock only through the shop the owner chose from their own shops", async () => {
    const user = userEvent.setup();
    vi.mocked(shopApi.listOwned).mockResolvedValue([
      shop("shop-1", "Lakshmi Stores"),
      shop("shop-3", "Second Store"),
    ]);
    vi.mocked(inventoryApi.get).mockReset().mockResolvedValue(detail(inventoryItem()));
    renderAsSignedIn(<MyShopProductsPage />, [PortalRole.PoojaShop]);

    await screen.findByText("Clay diya", { selector: "span" }, { timeout: 5000 });
    await user.click(screen.getByRole("combobox", { name: "Shop" }));
    await user.click(screen.getByRole("option", { name: "Second Store" }));
    await waitFor(() =>
      expect(vi.mocked(productAdminApi.list).mock.lastCall?.[0]).toEqual({
        kind: "shop",
        shopId: "shop-3",
      }),
    );

    await user.click(await screen.findByRole("button", { name: "Stock of Clay diya" }));
    await screen.findByRole("region", { name: "On hand" });
    expect(vi.mocked(inventoryApi.get).mock.calls).toEqual([
      [{ kind: "shop", shopId: "shop-3" }, "prod-1", expect.anything()],
    ]);
  });
});
