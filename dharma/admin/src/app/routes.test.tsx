import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { createMemoryRouter, RouterProvider } from "react-router";

import { AuthContext, type AuthContextValue } from "@/features/auth/authContext";
import { PortalRole } from "@/features/auth/roles";
import { productAdminApi, shopApi } from "@/features/catalog/api";
import { paged } from "@/features/catalog/testData";
import { inventoryApi } from "@/features/inventory/api";
import { orderApi } from "@/features/orders/api";
import {
  orderDetail,
  orderRow,
  orderSummary,
  otherShopId,
  shopId,
} from "@/features/orders/testData";
import { shopAdminApi } from "@/features/shops/api";
import { partnerRow } from "@/features/shops/testData";
import { createTestQueryClient } from "@/test/render";

import { AppProviders } from "./AppProviders";
import { routes } from "./routes";

vi.mock("@/features/shops/api", () => ({ shopAdminApi: { list: vi.fn() } }));
vi.mock("@/features/catalog/api", () => ({
  categoryAdminApi: {},
  productAdminApi: { list: vi.fn(), categoryOptions: vi.fn() },
  shopApi: { listAll: vi.fn(), listOwned: vi.fn() },
}));
vi.mock("@/features/inventory/api", () => ({
  inventoryApi: { get: vi.fn(), listMovements: vi.fn() },
}));
vi.mock("@/features/orders/api", () => ({
  orderApi: { list: vi.fn(), summary: vi.fn(), get: vi.fn(), act: vi.fn() },
}));

/** The portal's real route table, opened by a signed-in user with the given role. */
function openAs(role: PortalRole, path: string) {
  const auth: AuthContextValue = {
    status: "authenticated",
    user: { id: "user-1", displayName: "Asha", scope: role, roles: [role], sessionId: "session-1" },
    roles: [role],
    signOutReason: null,
    completeSignIn: vi.fn(),
    signOut: vi.fn().mockResolvedValue(undefined),
  };
  const router = createMemoryRouter(routes, { initialEntries: [path] });
  render(
    <AppProviders queryClient={createTestQueryClient()}>
      <AuthContext.Provider value={auth}>
        <RouterProvider router={router} />
      </AuthContext.Provider>
    </AppProviders>,
  );
  return router;
}

describe("routes: /shops", () => {
  beforeEach(() => {
    vi.mocked(shopAdminApi.list)
      .mockReset()
      .mockResolvedValue(paged([partnerRow()]));
  });

  it("opens shop management for administrators", async () => {
    openAs(PortalRole.Admin, "/shops");
    expect(await screen.findByRole("heading", { level: 1, name: "Shops" })).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: "Ganesh Pooja Mart" })).toBeInTheDocument();
  });

  it("refuses shop owners before asking the server for anything", async () => {
    openAs(PortalRole.PoojaShop, "/shops");
    expect(await screen.findByRole("heading", { name: "Access denied" })).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "Shops" })).toBeNull();
    expect(shopAdminApi.list).not.toHaveBeenCalled();
  });
});

// Stock details open only from the two product pages, so these guards also keep each role away from
// the other role's inventory routes.
describe("routes: product pages and their stock details", () => {
  beforeEach(() => {
    vi.mocked(productAdminApi.list).mockReset().mockResolvedValue(paged([]));
    vi.mocked(productAdminApi.categoryOptions).mockReset().mockResolvedValue([]);
    vi.mocked(shopApi.listAll).mockReset().mockResolvedValue([]);
    vi.mocked(shopApi.listOwned).mockReset().mockResolvedValue([]);
    vi.mocked(inventoryApi.get).mockReset();
  });

  it("refuses shop owners the administrators' product page", async () => {
    openAs(PortalRole.PoojaShop, "/catalog/products");
    expect(await screen.findByRole("heading", { name: "Access denied" })).toBeInTheDocument();
    expect(productAdminApi.list).not.toHaveBeenCalled();
    expect(inventoryApi.get).not.toHaveBeenCalled();
  });

  it("refuses administrators the shop owners' product page", async () => {
    openAs(PortalRole.Admin, "/my-shop/products");
    expect(await screen.findByRole("heading", { name: "Access denied" })).toBeInTheDocument();
    expect(shopApi.listOwned).not.toHaveBeenCalled();
    expect(inventoryApi.get).not.toHaveBeenCalled();
  });

  it("still opens the product pages for their own roles", async () => {
    openAs(PortalRole.Admin, "/catalog/products");
    expect(await screen.findByRole("heading", { level: 1, name: "Products" })).toBeInTheDocument();
    expect(await screen.findByText("No products found")).toBeInTheDocument();
  });
});

describe("routes: orders", () => {
  const owned = [{ id: shopId, name: "Lakshmi Stores", isActive: true }] as Awaited<
    ReturnType<typeof shopApi.listOwned>
  >;

  beforeEach(() => {
    vi.mocked(orderApi.list)
      .mockReset()
      .mockResolvedValue(paged([orderRow()]));
    vi.mocked(orderApi.summary).mockReset().mockResolvedValue(orderSummary());
    vi.mocked(orderApi.get).mockReset().mockResolvedValue(orderDetail());
    vi.mocked(shopApi.listAll).mockReset().mockResolvedValue([]);
    vi.mocked(shopApi.listOwned).mockReset().mockResolvedValue(owned);
  });

  it.each([
    [PortalRole.Admin, "/orders?status=2", "/orders/order-1"],
    [
      PortalRole.PoojaShop,
      `/my-shop/orders?status=2&shopId=${shopId}`,
      `/my-shop/orders/${shopId}/order-1`,
    ],
  ])(
    "leads %s from the list to an order and back to the same filters",
    async (role, list, path) => {
      const router = openAs(role, list);
      const user = userEvent.setup();
      await user.click(await screen.findByRole("link", { name: "DRM-0001" }));
      expect(
        await screen.findByRole("heading", { level: 1, name: "Order DRM-0001" }),
      ).toBeInTheDocument();
      expect(router.state.location.pathname).toBe(path);
      expect(router.state.location.search).toBe("");
      await user.click(screen.getByRole("link", { name: "Back to orders" }));
      await waitFor(() =>
        expect(router.state.location.pathname + router.state.location.search).toBe(list),
      );
    },
  );

  it.each([
    [PortalRole.PoojaShop, "/orders"],
    [PortalRole.PoojaShop, "/orders/order-1"],
    [PortalRole.Admin, "/my-shop/orders"],
    [PortalRole.Admin, `/my-shop/orders/${shopId}/order-1`],
  ])("refuses %s the page %s before asking the server", async (role, path) => {
    openAs(role, path);
    expect(await screen.findByRole("heading", { name: "Access denied" })).toBeInTheDocument();
    expect(orderApi.list).not.toHaveBeenCalled();
    expect(orderApi.get).not.toHaveBeenCalled();
  });

  it("does not ask for an order of a shop the owner does not own", async () => {
    openAs(PortalRole.PoojaShop, `/my-shop/orders/${otherShopId}/order-1`);
    expect(await screen.findByText("Order not available")).toBeInTheDocument();
    expect(orderApi.get).not.toHaveBeenCalled();
  });
});
