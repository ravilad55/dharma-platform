import { screen } from "@testing-library/react";

import { PortalRole } from "@/features/auth/roles";
import { renderAsSignedIn } from "@/test/render";

import { DashboardPage } from "./DashboardPage";

describe("DashboardPage", () => {
  it("lists all seven metrics as unavailable and shows no figures", () => {
    renderAsSignedIn(<DashboardPage />, [PortalRole.Admin]);

    const labels = [
      "Total customers",
      "Total shops",
      "Total pandits",
      "Total orders",
      "Total bookings",
      "Revenue",
      "Pending approvals",
    ];
    for (const label of labels) {
      const card = screen.getByRole("region", { name: label });
      expect(card).toHaveTextContent("Not available");
      expect(card.textContent).not.toMatch(/\d/);
    }
  });

  it("says that shops are managed on their own page, not that no API has them", () => {
    renderAsSignedIn(<DashboardPage />, [PortalRole.Admin]);
    const card = screen.getByRole("region", { name: "Total shops" });
    expect(card).toHaveTextContent(
      "Shops are listed on the Shops page, but the API has no summary for the dashboard yet.",
    );
    expect(screen.queryByText(/no API exposes/i)).not.toBeInTheDocument();
  });

  it("shows shop owners only the metrics that apply to their shop", () => {
    renderAsSignedIn(<DashboardPage />, [PortalRole.PoojaShop]);
    expect(
      screen.getAllByRole("region").map((card) => card.getAttribute("aria-labelledby")),
    ).toEqual(["stat-total-orders", "stat-revenue"]);
  });
});
