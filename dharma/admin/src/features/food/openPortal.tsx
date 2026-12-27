import { render } from "@testing-library/react";
import { createMemoryRouter, RouterProvider } from "react-router";

import { AppProviders } from "@/app/AppProviders";
import { routes } from "@/app/routes";
import { AuthContext, type AuthContextValue } from "@/features/auth/authContext";
import type { PortalRole } from "@/features/auth/roles";
import { createTestQueryClient } from "@/test/render";

/** For tests: the portal's real route table and layout, opened by a signed-in user. */
export function openPortal(
  path: string,
  { roles = [], isFoodPartner = false }: { roles?: PortalRole[]; isFoodPartner?: boolean },
) {
  const auth: AuthContextValue = {
    status: "authenticated",
    user: { id: "user-1", displayName: "Tara Test", scope: "", roles, sessionId: "session-1" },
    roles,
    isFoodPartner,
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
  return { router, auth };
}

export const asAdmin = { roles: ["ADMIN" as const] };
export const asPartner = { isFoodPartner: true };
