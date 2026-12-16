import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { PortalRole } from "@/features/auth/roles";
import { renderAsSignedIn } from "@/test/render";

import { productAdminApi, shopApi } from "./api";
import { ProductsPage } from "./ProductsPage";
import { paged, product } from "./testData";

vi.mock("./api", () => ({
  categoryAdminApi: {},
  productAdminApi: { list: vi.fn(), categoryOptions: vi.fn() },
  shopApi: { listAll: vi.fn() },
}));

const shopId = "6f1c2a9e-3b47-4d1e-9a51-0c7b2f6e8d10";
const adminScope = { kind: "admin" };

describe("ProductsPage", () => {
  beforeEach(() => {
    vi.mocked(productAdminApi.list)
      .mockReset()
      .mockResolvedValue(paged([product({ shopId })]));
    vi.mocked(productAdminApi.categoryOptions).mockReset().mockResolvedValue([]);
    vi.mocked(shopApi.listAll)
      .mockReset()
      .mockResolvedValue([
        { id: shopId, name: "Lakshmi Stores", ownerUserId: "owner-1", isActive: true },
      ]);
  });

  it("opens filtered to the shop in a link, and the filter can be cleared", async () => {
    const user = userEvent.setup();
    renderAsSignedIn(
      <ProductsPage />,
      [PortalRole.Admin],
      `/catalog/products?shopId=${shopId.toUpperCase()}`,
    );

    await screen.findByText("Clay diya", { selector: "span" });
    await waitFor(() =>
      expect(screen.getByRole("combobox", { name: "Shop" })).toHaveTextContent("Lakshmi Stores"),
    );
    expect(productAdminApi.list).toHaveBeenCalledWith(
      adminScope,
      { page: 1, pageSize: 20, status: "all", sort: "-updatedAt", shopId },
      expect.anything(),
    );

    await user.click(screen.getByRole("button", { name: "Clear" }));
    await waitFor(() =>
      expect(productAdminApi.list).toHaveBeenLastCalledWith(
        adminScope,
        expect.objectContaining({ shopId: "", page: 1 }),
        expect.anything(),
      ),
    );
  });

  it.each(["", "?shopId=", "?shopId=not-a-shop-id"])(
    "lists every shop's products for %j, as before",
    async (search) => {
      renderAsSignedIn(<ProductsPage />, [PortalRole.Admin], `/catalog/products${search}`);
      await screen.findByText("Clay diya", { selector: "span" });
      expect(vi.mocked(productAdminApi.list).mock.calls[0]?.[1]).toEqual({
        page: 1,
        pageSize: 20,
        status: "all",
        sort: "-updatedAt",
      });
      await waitFor(() => expect(screen.getByRole("combobox", { name: "Shop" })).toBeEnabled());
      expect(screen.getByRole("combobox", { name: "Shop" })).not.toHaveTextContent(
        "Lakshmi Stores",
      );
    },
  );
});
