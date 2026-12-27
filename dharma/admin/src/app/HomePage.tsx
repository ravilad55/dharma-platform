import { Navigate } from "react-router";

import { useAuth } from "@/features/auth/authContext";
import { DashboardPage } from "@/features/dashboard/DashboardPage";

/** The dashboard belongs to the portal roles; somebody who is only a food partner starts at their business. */
export function HomePage() {
  const { roles, isFoodPartner } = useAuth();
  if (roles.length === 0 && isFoodPartner) return <Navigate to="/partner/food/business" replace />;
  return <DashboardPage />;
}
