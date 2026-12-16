import type { AdminUser } from "@/features/access-control/types";

import type { ShopDetail, ShopListItem, ShopView } from "./types";

/** A partner shop as the list reports it. Its owner's phone only ever arrives masked. */
export function partnerRow(overrides: Partial<ShopListItem> = {}): ShopListItem {
  return {
    id: "6f1c2a9e-3b47-4d1e-9a51-0c7b2f6e8d10",
    name: "Ganesh Pooja Mart",
    operatedBy: "partner",
    isActive: true,
    city: "Thane",
    ownerUserId: "owner-1",
    ownerDisplayName: "Asha Patel",
    ownerMaskedPhone: "+91******3210",
    ownerIsActive: true,
    productCount: 42,
    createdAtUtc: "2026-12-01T09:15:00Z",
    updatedAtUtc: "2026-12-10T11:02:31Z",
    version: "v1-100",
    ...overrides,
  };
}

/** A new Dharma shop: no owner, inactive, no products yet. */
export function dharmaRow(overrides: Partial<ShopListItem> = {}): ShopListItem {
  return partnerRow({
    id: "9d0c5b1e-7a2f-4c3d-b8e6-5f4a3b2c1d0e",
    name: "Dharma Samagri Store",
    operatedBy: "dharma",
    isActive: false,
    city: null,
    ownerUserId: null,
    ownerDisplayName: null,
    ownerMaskedPhone: null,
    ownerIsActive: null,
    productCount: 0,
    version: "v1-200",
    ...overrides,
  });
}

/** The detail of `partnerRow`, with the shop's own (business) contact details. */
export function partnerView(overrides: Partial<ShopView> = {}): ShopView {
  return {
    ...partnerRow(),
    description: "Pooja samagri since 1990",
    contactPhone: "+91 22 2534 0000",
    contactEmail: "orders@example.com",
    ...overrides,
  };
}

/** What a command returns: the shop without the owner summary and the product count. */
export function saved(view: ShopView): ShopDetail {
  return {
    id: view.id,
    name: view.name,
    operatedBy: view.operatedBy,
    ownerUserId: view.ownerUserId,
    description: view.description,
    contactPhone: view.contactPhone,
    contactEmail: view.contactEmail,
    city: view.city,
    isActive: view.isActive,
    createdAtUtc: view.createdAtUtc,
    updatedAtUtc: view.updatedAtUtc,
    version: view.version,
  };
}

/** An eligible owner as the users API reports them (phone masked). */
export function shopOwner(overrides: Partial<AdminUser> = {}): AdminUser {
  return {
    id: "owner-2",
    displayName: "Ravi Kumar",
    maskedPhone: "+91******1234",
    isActive: true,
    roles: ["CUSTOMER", "POOJA_SHOP"],
    createdAtUtc: "2026-11-01T08:00:00Z",
    version: "r1-0000000000000001",
    ...overrides,
  };
}
