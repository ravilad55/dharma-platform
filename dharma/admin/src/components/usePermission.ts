import { useAuth } from "@/features/auth/authContext";
import { hasAnyRole, type PortalRole } from "@/features/auth/roles";

/** Whether the signed-in user holds any of the roles. UI shaping only: the API authorizes. */
export function usePermission(allowed: readonly PortalRole[]): boolean {
  return hasAnyRole(useAuth().roles, allowed);
}
