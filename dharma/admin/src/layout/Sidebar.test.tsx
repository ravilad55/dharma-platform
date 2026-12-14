import { screen, within } from "@testing-library/react";

import { PortalRole } from "@/features/auth/roles";
import { renderAsSignedIn } from "@/test/render";

import { Sidebar } from "./Sidebar";

function navLinks() {
  return within(screen.getByRole("navigation", { name: "Main navigation" }))
    .getAllByRole("link")
    .map((link) => link.textContent);
}

describe("Sidebar", () => {
  it("shows every management module to administrators", () => {
    renderAsSignedIn(<Sidebar />, [PortalRole.Admin]);
    const links = navLinks().join("|");
    for (const label of [
      "Dashboard",
      "Customers",
      "Shops",
      "Pandits",
      "Product categories",
      "Products",
      "Orders",
      "Bookings",
      "Roles & permissions",
    ]) {
      expect(links).toContain(label);
    }
    expect(links).not.toContain("My shop");
  });

  it("limits shop owners to their own shop", () => {
    renderAsSignedIn(<Sidebar />, [PortalRole.PoojaShop]);
    expect(navLinks()).toEqual(["Dashboard", "My shop productsPlanned", "My shop ordersPlanned"]);
  });

  it("marks the current page", () => {
    renderAsSignedIn(<Sidebar />, [PortalRole.Admin], "/catalog/products");
    expect(screen.getByRole("link", { name: "Products" })).toHaveAttribute("aria-current", "page");
  });
});
