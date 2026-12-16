import { render, screen } from "@testing-library/react";
import { createMemoryRouter, RouterProvider } from "react-router";

import { AuthContext, type AuthContextValue } from "@/features/auth/authContext";
import { PortalRole } from "@/features/auth/roles";
import { paged } from "@/features/catalog/testData";
import { shopAdminApi } from "@/features/shops/api";
import { partnerRow } from "@/features/shops/testData";
import { createTestQueryClient } from "@/test/render";

import { AppProviders } from "./AppProviders";
import { routes } from "./routes";

vi.mock("@/features/shops/api", () => ({ shopAdminApi: { list: vi.fn() } }));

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
