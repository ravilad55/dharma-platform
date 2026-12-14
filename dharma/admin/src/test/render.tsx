import { QueryClient } from "@tanstack/react-query";
import { render } from "@testing-library/react";
import type { ReactElement } from "react";
import { createMemoryRouter, RouterProvider, type RouteObject } from "react-router";

import { AppProviders } from "@/app/AppProviders";
import { AuthContext, type AuthContextValue } from "@/features/auth/authContext";
import type { PortalRole } from "@/features/auth/roles";

export function createTestQueryClient() {
  return new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
}

/** Renders routes with the real providers (theme, query client, AuthProvider). */
export function renderRoutes(routes: RouteObject[], initialPath = "/") {
  const router = createMemoryRouter(routes, { initialEntries: [initialPath] });
  const queryClient = createTestQueryClient();
  const view = render(
    <AppProviders queryClient={queryClient}>
      <RouterProvider router={router} />
    </AppProviders>,
  );
  return { ...view, router, queryClient };
}

/** Renders an element as a signed-in portal user with the given roles, using a stub auth context. */
export function renderAsSignedIn(element: ReactElement, roles: PortalRole[], path = "/") {
  const auth: AuthContextValue = {
    status: "authenticated",
    user: {
      id: "user-1",
      displayName: "Asha Admin",
      scope: roles[0] ?? "",
      roles,
      sessionId: "session-1",
    },
    roles,
    signOutReason: null,
    completeSignIn: vi.fn(),
    signOut: vi.fn().mockResolvedValue(undefined),
  };
  const router = createMemoryRouter([{ path: "*", element }], { initialEntries: [path] });
  const queryClient = createTestQueryClient();
  const view = render(
    <AppProviders queryClient={queryClient}>
      <AuthContext.Provider value={auth}>
        <RouterProvider router={router} />
      </AuthContext.Provider>
    </AppProviders>,
  );
  return { ...view, auth, router, queryClient };
}
