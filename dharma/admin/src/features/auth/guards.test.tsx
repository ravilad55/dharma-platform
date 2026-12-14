import { screen } from "@testing-library/react";
import { Route, Routes } from "react-router";

import { renderAsSignedIn, renderRoutes } from "@/test/render";

import { RequireAuth, RequireRole } from "./guards";
import { PortalRole } from "./roles";

describe("RequireAuth", () => {
  it("redirects anonymous visitors to the login page", async () => {
    renderRoutes(
      [
        { path: "/login", element: <p>Login screen</p> },
        { element: <RequireAuth />, children: [{ path: "/orders", element: <p>Orders</p> }] },
      ],
      "/orders",
    );

    expect(await screen.findByText("Login screen")).toBeInTheDocument();
    expect(screen.queryByText("Orders")).not.toBeInTheDocument();
  });
});

describe("RequireRole", () => {
  const page = (
    <Routes>
      <Route
        path="*"
        element={
          <RequireRole allowed={[PortalRole.Admin]}>
            <p>Admin only content</p>
          </RequireRole>
        }
      />
    </Routes>
  );

  it("shows the page to allowed roles", () => {
    renderAsSignedIn(page, [PortalRole.Admin]);
    expect(screen.getByText("Admin only content")).toBeInTheDocument();
  });

  it("blocks shop owners from admin-only pages", () => {
    renderAsSignedIn(page, [PortalRole.PoojaShop]);
    expect(screen.getByRole("heading", { name: "Access denied" })).toBeInTheDocument();
    expect(screen.queryByText("Admin only content")).not.toBeInTheDocument();
  });
});
