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
