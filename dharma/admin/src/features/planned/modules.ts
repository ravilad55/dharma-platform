/**
 * Management modules that appear in navigation but cannot be built yet because the backend has no
 * supporting API. Each entry lists the capabilities the admin API must provide (server-side
 * authorization, pagination and audit logging included). See docs/development/admin-panel-phase-1.md
 * for the proposed endpoint list.
 */
export interface PlannedModule {
  title: string;
  summary: string;
  requiredCapabilities: string[];
}

export const plannedModules = {
  customers: {
    title: "Customers",
    summary:
      "Search customers, view their profile, addresses and order history, and suspend accounts.",
    requiredCapabilities: [
      "List and search customers with pagination",
      "View a customer's profile, addresses and orders",
      "Activate or suspend a customer account (audited)",
    ],
  },
  pandits: {
    title: "Pandits",
    summary: "Onboard and verify pandits, manage their services, availability and visibility.",
    requiredCapabilities: [
      "List all pandits, including inactive ones",
      "Create and edit pandit profiles and services",
      "Approve, activate or deactivate pandits (audited)",
      "Manage availability slots",
    ],
  },
  shops: {
    title: "Shops",
    summary: "Register Pooja Samagri shops, assign owners and control whether a shop is live.",
    requiredCapabilities: [
      "List all shops, including inactive ones",
      "Create and edit shops and assign their owner",
      "Activate or deactivate a shop (audited)",
    ],
  },
  orders: {
    title: "Orders",
    summary: "Monitor every order and move orders through fulfilment.",
    requiredCapabilities: [
      "List all orders with filters for status, shop and date",
      "View order details, items, address snapshot and status history",
      "Change order status through the order state machine (audited)",
    ],
  },
  bookings: {
    title: "Bookings",
    summary: "Monitor pandit bookings, reschedules, cancellations and refunds.",
    requiredCapabilities: [
      "Booking module: reservations, booking state machine and payment verification",
      "List and view bookings across pandits",
    ],
  },
  accessControl: {
    title: "Roles & permissions",
    summary: "Grant and revoke admin and shop-owner access.",
    requiredCapabilities: [
      "ADMIN and POOJA_SHOP roles issued in access tokens",
      "List users with their roles",
      "Assign and revoke roles (audited)",
    ],
  },
  myShopProducts: {
    title: "My shop products",
    summary: "Manage the products of the shop you own.",
    requiredCapabilities: [
      "Shop-owner products API limited to the owner's shop",
      "Create, edit, price and hide products",
    ],
  },
  myShopOrders: {
    title: "My shop orders",
    summary: "See and fulfil orders placed with your shop.",
    requiredCapabilities: [
      "Shop-owner orders API limited to the owner's shop",
      "Update fulfilment status (audited)",
    ],
  },
} satisfies Record<string, PlannedModule>;

export type PlannedModuleKey = keyof typeof plannedModules;
