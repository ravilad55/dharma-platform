import EventAvailableOutlinedIcon from "@mui/icons-material/EventAvailableOutlined";
import HowToRegOutlinedIcon from "@mui/icons-material/HowToRegOutlined";
import PaymentsOutlinedIcon from "@mui/icons-material/PaymentsOutlined";
import PeopleAltOutlinedIcon from "@mui/icons-material/PeopleAltOutlined";
import ReceiptLongOutlinedIcon from "@mui/icons-material/ReceiptLongOutlined";
import SelfImprovementOutlinedIcon from "@mui/icons-material/SelfImprovementOutlined";
import StorefrontOutlinedIcon from "@mui/icons-material/StorefrontOutlined";
import type { ReactNode } from "react";

import { PortalRole } from "@/features/auth/roles";

export interface DashboardMetric {
  key: string;
  label: string;
  icon: ReactNode;
  roles: readonly PortalRole[];
  /**
   * Why the figure cannot be shown. Every metric is unavailable today: the API has no summary for the
   * dashboard (the counts of orders belong to the orders page), and the customer endpoints are scoped to the signed-in customer. Customer endpoints
   * must not be used to approximate platform totals.
   */
  unavailableReason: string;
}

const admin = [PortalRole.Admin] as const;
const everyone = [PortalRole.Admin, PortalRole.PoojaShop] as const;

export const dashboardMetrics: DashboardMetric[] = [
  {
    key: "customers",
    label: "Total customers",
    icon: <PeopleAltOutlinedIcon />,
    roles: admin,
    unavailableReason: "No admin endpoint reports customer counts.",
  },
  {
    key: "shops",
    label: "Total shops",
    icon: <StorefrontOutlinedIcon />,
    roles: admin,
    unavailableReason:
      "Shops are listed on the Shops page, but the API has no summary for the dashboard yet.",
  },
  {
    key: "pandits",
    label: "Total pandits",
    icon: <SelfImprovementOutlinedIcon />,
    roles: admin,
    unavailableReason:
      "Pandits are listed on the Pandits page, but the API has no summary for the dashboard yet.",
  },
  {
    key: "orders",
    label: "Total orders",
    icon: <ReceiptLongOutlinedIcon />,
    roles: everyone,
    unavailableReason: "Orders are counted on the orders page, not on the dashboard yet.",
  },
  {
    key: "bookings",
    label: "Total bookings",
    icon: <EventAvailableOutlinedIcon />,
    roles: admin,
    unavailableReason: "Bookings are not implemented in the backend yet.",
  },
  {
    key: "revenue",
    label: "Revenue",
    icon: <PaymentsOutlinedIcon />,
    roles: everyone,
    unavailableReason: "Payments are not implemented, so no order has been paid.",
  },
  {
    key: "approvals",
    label: "Pending approvals",
    icon: <HowToRegOutlinedIcon />,
    roles: admin,
    unavailableReason:
      "Pandits awaiting verification are listed on the Pandits page. Shops have no approval workflow.",
  },
];
