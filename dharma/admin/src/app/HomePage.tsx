import { Navigate } from "react-router";

import { useAuth } from "@/features/auth/authContext";
import { DashboardPage } from "@/features/dashboard/DashboardPage";

/** The dashboard belongs to the portal roles; a food partner or Pandit without one starts at their own page. */
export function HomePage() {
  const { roles, isFoodPartner, isPanditPartner } = useAuth();
  if (roles.length === 0 && isFoodPartner) return <Navigate to="/partner/food/business" replace />;
  if (roles.length === 0 && isPanditPartner) return <Navigate to="/partner/pandit" replace />;
  return <DashboardPage />;
}
