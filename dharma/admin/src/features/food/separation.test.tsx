import { screen, within } from "@testing-library/react";

import { PortalRole } from "@/features/auth/roles";
import { serveApi } from "@/test/fakeApi";

import { asAdmin, asPartner, openPortal } from "./openPortal";
import { businessId, outletId, partnerBusiness } from "./testData";

const refused = () => screen.findByRole("heading", { level: 1, name: "Access denied" });
const adminFood = [
  "/food/businesses",
  `/food/businesses/${businessId}`,
  `/food/businesses/${businessId}/outlets/${outletId}`,
  `/food/businesses/${businessId}/outlets/${outletId}/menu`,
  "/food/orders",
  "/food/orders/order-1",
];
const partnerFood = [
  "/partner/food/business",
  "/partner/food/outlets",
  `/partner/food/outlets/${outletId}`,
  `/partner/food/outlets/${outletId}/menu`,
  "/partner/food/orders",
  "/partner/food/kitchen",
  `/partner/food/orders/${outletId}/order-1`,
];

describe("separation of administrators, shop owners and food partners", () => {
  it.each([
    "/customers",
    "/pandits",
    "/shops",
    "/catalog/categories",
    "/catalog/products",
    "/orders",
    "/orders/order-1",
    "/bookings",
    "/access-control",
    "/my-shop/products",
    "/my-shop/orders",
    "/my-shop/orders/shop-1/order-1",
    ...adminFood,
  ])("refuses a food partner %s before asking the server", async (path) => {
    const api = serveApi({});
    openPortal(path, asPartner);
    await refused();
    expect(api.requests).toEqual([]);
  });

  it.each(adminFood)("refuses a Pooja shop owner %s before asking the server", async (path) => {
    const api = serveApi({});
    openPortal(path, { roles: [PortalRole.PoojaShop] });
    await refused();
    expect(api.requests).toEqual([]);
  });

  it.each(partnerFood)("refuses an administrator without a membership %s", async (path) => {
    const api = serveApi({});
    openPortal(path, asAdmin);
    await refused();
    expect(api.requests).toEqual([]);
  });

  it("starts a food partner at the own business instead of the dashboard", async () => {
    serveApi({
      "GET /partner/food/businesses": [partnerBusiness()],
      [`GET /partner/food/businesses/${businessId}/outlets`]: [],
    });
    const { router } = openPortal("/", asPartner);
    await screen.findByRole("heading", { level: 1, name: "My business" });
    expect(router.state.location.pathname).toBe("/partner/food/business");
  });

  it("offers Food businesses to administrators, and none of the partner pages", async () => {
    serveApi({});
    openPortal("/", asAdmin);
    const navigation = within(await screen.findByRole("navigation", { name: "Main navigation" }));
    expect(navigation.getByRole("link", { name: "Food businesses" })).toBeVisible();
    expect(navigation.getByRole("link", { name: "Shops" })).toBeVisible();
    expect(navigation.queryByRole("link", { name: "My outlets" })).toBeNull();
  });
});
