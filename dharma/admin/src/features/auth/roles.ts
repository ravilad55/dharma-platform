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
  /** An additional right of an administrator: reads the contact data of Pooja bookings. */
  BookingContact: "BOOKING_CONTACT",
} as const;

export type PortalRole = (typeof PortalRole)[keyof typeof PortalRole];

const portalRoles: readonly string[] = Object.values(PortalRole);

export const roleLabels: Record<PortalRole, string> = {
  ADMIN: "Platform administrator",
  POOJA_SHOP: "Pooja shop owner",
  CONTENT_APPROVER: "Content approver",
  BOOKING_CONTACT: "Booking contact data",
};

/** Roles that only add something to the administrator role. The server asks for both. */
export const administratorExtras: readonly PortalRole[] = [
  PortalRole.ContentApprover,
  PortalRole.BookingContact,
];

function isPortalRole(value: string): value is PortalRole {
  return portalRoles.includes(value);
}

/**
 * Portal roles granted to the user by the server. Anything else (e.g. CUSTOMER) grants nothing, and
 * neither does an additional right of somebody who is no administrator: the server asks for both.
 */
export function getPortalRoles(user: Pick<CurrentUser, "roles">): PortalRole[] {
  const roles = [...new Set((user.roles ?? []).filter(isPortalRole))];
  return roles.includes(PortalRole.Admin)
    ? roles
    : roles.filter((role) => !administratorExtras.includes(role));
}

export function hasAnyRole(
  granted: readonly PortalRole[],
  allowed: readonly PortalRole[],
): boolean {
  return allowed.some((role) => granted.includes(role));
}
