import { getPortalRoles, hasAnyRole, PortalRole } from "./roles";

describe("getPortalRoles", () => {
  it("grants nothing to customer accounts", () => {
    expect(getPortalRoles({ roles: ["CUSTOMER"] })).toEqual([]);
    expect(getPortalRoles({ roles: [] })).toEqual([]);
  });

  it("recognises the admin and pooja shop roles", () => {
    expect(getPortalRoles({ roles: ["ADMIN"] })).toEqual([PortalRole.Admin]);
    expect(getPortalRoles({ roles: ["POOJA_SHOP"] })).toEqual([PortalRole.PoojaShop]);
  });

  it("keeps every portal role of a multi-role account and ignores the others", () => {
    expect(getPortalRoles({ roles: ["ADMIN", "CUSTOMER", "POOJA_SHOP", "ADMIN"] })).toEqual([
      PortalRole.Admin,
      PortalRole.PoojaShop,
    ]);
  });

  it.each(["CONTENT_APPROVER", "BOOKING_CONTACT"])(
    "counts %s only together with the administrator role",
    (extra) => {
      expect(getPortalRoles({ roles: [extra] })).toEqual([]);
      expect(getPortalRoles({ roles: ["POOJA_SHOP", extra] })).toEqual([PortalRole.PoojaShop]);
      expect(getPortalRoles({ roles: [extra, "ADMIN"] })).toEqual([extra, PortalRole.Admin]);
    },
  );

  it("is case-sensitive and rejects unknown codes", () => {
    expect(getPortalRoles({ roles: ["admin", ""] })).toEqual([]);
  });
});

describe("hasAnyRole", () => {
  it("requires at least one allowed role", () => {
    expect(hasAnyRole([PortalRole.PoojaShop], [PortalRole.Admin])).toBe(false);
    expect(hasAnyRole([PortalRole.Admin], [PortalRole.Admin, PortalRole.PoojaShop])).toBe(true);
    expect(hasAnyRole([], [PortalRole.Admin])).toBe(false);
  });
});
