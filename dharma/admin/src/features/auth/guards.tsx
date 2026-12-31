import type { ReactNode } from "react";
import { Navigate, Outlet, useLocation } from "react-router";

import { ForbiddenPage } from "@/features/errors/ForbiddenPage";

import { useAuth } from "./authContext";
import { hasAnyRole, type PortalRole } from "./roles";

/** Sends anonymous visitors to the login page, remembering where they were going. */
export function RequireAuth() {
  const { status } = useAuth();
  const location = useLocation();
  if (status !== "authenticated") {
    return <Navigate to="/login" replace state={{ from: location.pathname }} />;
  }
  return <Outlet />;
}

/** Food partner pages: for members of a food business, whatever other roles they have or lack. */
export function RequireFoodPartner({ children }: { children: ReactNode }) {
  const { isFoodPartner } = useAuth();
  return isFoodPartner ? children : <ForbiddenPage />;
}

/** The own page of a Pandit: for accounts that an administrator linked to one. */
export function RequirePanditPartner({ children }: { children: ReactNode }) {
  const { isPanditPartner } = useAuth();
  return isPanditPartner ? children : <ForbiddenPage />;
}

/** Hides a page from roles that may not use it. The API must enforce the same rule. */
export function RequireRole({
  allowed,
  children,
}: {
  allowed: readonly PortalRole[];
  children: ReactNode;
}) {
  const { roles } = useAuth();
  return hasAnyRole(roles, allowed) ? children : <ForbiddenPage />;
}
