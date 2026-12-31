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

  it("offers shop management as available, not planned", () => {
    renderAsSignedIn(<Sidebar />, [PortalRole.Admin]);
    expect(navLinks()).toContain("Shops");
    expect(navLinks()).not.toContain("ShopsPlanned");
  });

  it("offers Pandits as available, and the own profile only to a linked account", () => {
    renderAsSignedIn(<Sidebar />, [PortalRole.Admin]);
    expect(navLinks()).toContain("Pandits");
    expect(navLinks()).not.toContain("My profile");
  });

  it("offers orders as available, and bookings still as planned", () => {
    renderAsSignedIn(<Sidebar />, [PortalRole.Admin]);
    expect(navLinks()).toContain("Orders");
    expect(navLinks()).toContain("BookingsPlanned");
  });

  it("keeps Orders marked while one order is open", () => {
    renderAsSignedIn(<Sidebar />, [PortalRole.Admin], "/orders/order-1");
    expect(screen.getByRole("link", { name: "Orders" })).toHaveAttribute("aria-current", "page");
  });

  it("limits shop owners to their own shop", () => {
    renderAsSignedIn(<Sidebar />, [PortalRole.PoojaShop]);
    expect(navLinks()).toEqual(["Dashboard", "My shop products", "My shop orders"]);
  });

  it("groups the links in lists that contain only list items, named after their section", () => {
    renderAsSignedIn(<Sidebar />, [PortalRole.Admin]);
    const navigation = screen.getByRole("navigation", { name: "Main navigation" });
    const [first, ...titled] = within(navigation).getAllByRole("list");

    for (const list of [first!, ...titled]) {
      expect(new Set([...list.children].map((child) => child.tagName))).toEqual(new Set(["LI"]));
    }
    expect(first).not.toHaveAttribute("aria-labelledby");
    expect(titled).toHaveLength(4);
    ["People", "Catalog", "Operations", "Administration"].forEach((title, index) => {
      expect(titled[index]).toHaveAccessibleName(title);
      expect(within(titled[index]!).queryByText(title)).not.toBeInTheDocument();
    });
    // Every link is one item, so screen readers announce "1 of 4" and not one long run of links.
    for (const link of within(navigation).getAllByRole("link")) {
      expect(link.parentElement?.tagName).toBe("LI");
      expect(link.parentElement?.children).toHaveLength(1);
    }
  });

  it("marks the current page", () => {
    renderAsSignedIn(<Sidebar />, [PortalRole.Admin], "/catalog/products");
    expect(screen.getByRole("link", { name: "Products" })).toHaveAttribute("aria-current", "page");
  });
});
