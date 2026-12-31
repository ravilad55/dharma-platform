import type { CurrentUser } from "./types";

/**
 * Role codes that may use the admin portal. The codes come from the requirements document
 * (docs/requirements, §13 Security: CUSTOMER, PANDIT, POOJA_SHOP, RESTAURANT, DELIVERY_PARTNER,
 * ADMIN). These checks only shape the UI; the API authorizes every request.
 */
export const PortalRole = {
  Admin: "ADMIN",
  PoojaShop: "POOJA_SHOP",
  /** An additional right of an administrator: approves and publishes the Pooja catalogue. */
  ContentApprover: "CONTENT_APPROVER",
} as const;

export type PortalRole = (typeof PortalRole)[keyof typeof PortalRole];

const portalRoles: readonly string[] = Object.values(PortalRole);

export const roleLabels: Record<PortalRole, string> = {
  ADMIN: "Platform administrator",
  POOJA_SHOP: "Pooja shop owner",
  CONTENT_APPROVER: "Content approver",
};

function isPortalRole(value: string): value is PortalRole {
  return portalRoles.includes(value);
}

/**
 * Portal roles granted to the user by the server. Anything else (e.g. CUSTOMER) grants nothing, and
 * neither does a content approver who is no administrator: the server asks for both.
 */
export function getPortalRoles(user: Pick<CurrentUser, "roles">): PortalRole[] {
  const roles = [...new Set((user.roles ?? []).filter(isPortalRole))];
  return roles.includes(PortalRole.Admin)
    ? roles
    : roles.filter((role) => role !== PortalRole.ContentApprover);
}

export function hasAnyRole(
  granted: readonly PortalRole[],
  allowed: readonly PortalRole[],
): boolean {
  return allowed.some((role) => granted.includes(role));
}
