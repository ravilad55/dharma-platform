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
  bookings: {
    title: "Bookings",
    summary: "Monitor pandit bookings, reschedules, cancellations and refunds.",
    requiredCapabilities: [
      "Booking module: reservations, booking state machine and payment verification",
      "List and view bookings across pandits",
    ],
  },
} satisfies Record<string, PlannedModule>;

export type PlannedModuleKey = keyof typeof plannedModules;
