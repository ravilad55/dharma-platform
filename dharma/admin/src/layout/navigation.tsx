import AdminPanelSettingsOutlinedIcon from "@mui/icons-material/AdminPanelSettingsOutlined";
import CategoryOutlinedIcon from "@mui/icons-material/CategoryOutlined";
import DashboardOutlinedIcon from "@mui/icons-material/DashboardOutlined";
import EventAvailableOutlinedIcon from "@mui/icons-material/EventAvailableOutlined";
import Inventory2OutlinedIcon from "@mui/icons-material/Inventory2Outlined";
import PeopleAltOutlinedIcon from "@mui/icons-material/PeopleAltOutlined";
import ReceiptLongOutlinedIcon from "@mui/icons-material/ReceiptLongOutlined";
import SelfImprovementOutlinedIcon from "@mui/icons-material/SelfImprovementOutlined";
import SoupKitchenOutlinedIcon from "@mui/icons-material/SoupKitchenOutlined";
import RestaurantOutlinedIcon from "@mui/icons-material/RestaurantOutlined";
import StorefrontOutlinedIcon from "@mui/icons-material/StorefrontOutlined";
import type { ReactNode } from "react";

import { hasAnyRole, PortalRole } from "@/features/auth/roles";

export interface NavItem {
  label: string;
  path: string;
  icon: ReactNode;
  roles: readonly PortalRole[];
  /** "planned" items open a page that explains which backend support is still missing. */
  availability: "available" | "planned";
}

export interface NavSection {
  title?: string;
  /** For members of a food business instead of for roles. */
  foodPartner?: boolean;
  items: NavItem[];
}

const admin = [PortalRole.Admin] as const;
const shopOwner = [PortalRole.PoojaShop] as const;
const everyone = [PortalRole.Admin, PortalRole.PoojaShop] as const;

export const navSections: NavSection[] = [
  {
    items: [
      {
        label: "Dashboard",
        path: "/",
        icon: <DashboardOutlinedIcon />,
        roles: everyone,
        availability: "available",
      },
    ],
  },
  {
    title: "People",
    items: [
      {
        label: "Customers",
        path: "/customers",
        icon: <PeopleAltOutlinedIcon />,
        roles: admin,
        availability: "planned",
      },
      {
        label: "Pandits",
        path: "/pandits",
        icon: <SelfImprovementOutlinedIcon />,
        roles: admin,
        availability: "planned",
      },
    ],
  },
  {
    title: "Catalog",
    items: [
      {
        label: "Shops",
        path: "/shops",
        icon: <StorefrontOutlinedIcon />,
        roles: admin,
        availability: "available",
      },
      {
        label: "Food businesses",
        path: "/food/businesses",
        icon: <RestaurantOutlinedIcon />,
        roles: admin,
        availability: "available",
      },
      {
        label: "Product categories",
        path: "/catalog/categories",
        icon: <CategoryOutlinedIcon />,
        roles: admin,
        availability: "available",
      },
      {
        label: "Products",
        path: "/catalog/products",
        icon: <Inventory2OutlinedIcon />,
        roles: admin,
        availability: "available",
      },
      {
        label: "My shop products",
        path: "/my-shop/products",
        icon: <Inventory2OutlinedIcon />,
        roles: shopOwner,
        availability: "available",
      },
    ],
  },
  {
    title: "Operations",
    items: [
      {
        label: "Orders",
        path: "/orders",
        icon: <ReceiptLongOutlinedIcon />,
        roles: admin,
        availability: "available",
      },
      {
        label: "Food orders",
        path: "/food/orders",
        icon: <ReceiptLongOutlinedIcon />,
        roles: admin,
        availability: "available",
      },
      {
        label: "My shop orders",
        path: "/my-shop/orders",
        icon: <ReceiptLongOutlinedIcon />,
        roles: shopOwner,
        availability: "available",
      },
      {
        label: "Bookings",
        path: "/bookings",
        icon: <EventAvailableOutlinedIcon />,
        roles: admin,
        availability: "planned",
      },
    ],
  },
  {
    title: "My food business",
    foodPartner: true,
    items: [
      {
        label: "Orders",
        path: "/partner/food/orders",
        icon: <ReceiptLongOutlinedIcon />,
        roles: [],
        availability: "available",
      },
      {
        label: "Kitchen",
        path: "/partner/food/kitchen",
        icon: <SoupKitchenOutlinedIcon />,
        roles: [],
        availability: "available",
      },
      {
        label: "My business",
        path: "/partner/food/business",
        icon: <RestaurantOutlinedIcon />,
        roles: [],
        availability: "available",
      },
      {
        label: "My outlets",
        path: "/partner/food/outlets",
        icon: <StorefrontOutlinedIcon />,
        roles: [],
        availability: "available",
      },
    ],
  },
  {
    title: "Administration",
    items: [
      {
        label: "Roles & permissions",
        path: "/access-control",
        icon: <AdminPanelSettingsOutlinedIcon />,
        roles: admin,
        availability: "available",
      },
    ],
  },
];

/** Navigation filtered to what the signed-in user may open; empty sections are dropped. */
export function navigationFor(roles: readonly PortalRole[], isFoodPartner = false): NavSection[] {
  return navSections
    .map((section) => ({
      ...section,
      items: section.foodPartner
        ? isFoodPartner
          ? section.items
          : []
        : section.items.filter((item) => hasAnyRole(roles, item.roles)),
    }))
    .filter((section) => section.items.length > 0);
}
