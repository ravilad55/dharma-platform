import type { RouteObject } from "react-router";

import { AccessControlPage } from "@/features/access-control/AccessControlPage";
import { LoginPage } from "@/features/auth/LoginPage";
import { RequireAuth, RequireRole } from "@/features/auth/guards";
import { PortalRole } from "@/features/auth/roles";
import { CategoriesPage } from "@/features/catalog/CategoriesPage";
import { MyShopProductsPage } from "@/features/catalog/MyShopProductsPage";
import { ProductsPage } from "@/features/catalog/ProductsPage";
import { DashboardPage } from "@/features/dashboard/DashboardPage";
import { NotFoundPage } from "@/features/errors/NotFoundPage";
import { PlannedModulePage } from "@/features/planned/PlannedModulePage";
import { ShopsPage } from "@/features/shops/ShopsPage";
import { AdminLayout } from "@/layout/AdminLayout";

const admin = [PortalRole.Admin] as const;
const shopOwner = [PortalRole.PoojaShop] as const;

export const routes: RouteObject[] = [
  { path: "/login", element: <LoginPage /> },
  {
    element: <RequireAuth />,
    children: [
      {
        element: <AdminLayout />,
        children: [
          { index: true, element: <DashboardPage /> },
          {
            path: "customers",
            element: (
              <RequireRole allowed={admin}>
                <PlannedModulePage moduleKey="customers" />
              </RequireRole>
            ),
          },
          {
            path: "pandits",
            element: (
              <RequireRole allowed={admin}>
                <PlannedModulePage moduleKey="pandits" />
              </RequireRole>
            ),
          },
          {
            path: "shops",
            element: (
              <RequireRole allowed={admin}>
                <ShopsPage />
              </RequireRole>
            ),
          },
          {
            path: "catalog/categories",
            element: (
              <RequireRole allowed={admin}>
                <CategoriesPage />
              </RequireRole>
            ),
          },
          {
            path: "catalog/products",
            element: (
              <RequireRole allowed={admin}>
                <ProductsPage />
              </RequireRole>
            ),
          },
          {
            path: "orders",
            element: (
              <RequireRole allowed={admin}>
                <PlannedModulePage moduleKey="orders" />
              </RequireRole>
            ),
          },
          {
            path: "bookings",
            element: (
              <RequireRole allowed={admin}>
                <PlannedModulePage moduleKey="bookings" />
              </RequireRole>
            ),
          },
          {
            path: "access-control",
            element: (
              <RequireRole allowed={admin}>
                <AccessControlPage />
              </RequireRole>
            ),
          },
          {
            path: "my-shop/products",
            element: (
              <RequireRole allowed={shopOwner}>
                <MyShopProductsPage />
              </RequireRole>
            ),
          },
          {
            path: "my-shop/orders",
            element: (
              <RequireRole allowed={shopOwner}>
                <PlannedModulePage moduleKey="myShopOrders" />
              </RequireRole>
            ),
          },
          { path: "*", element: <NotFoundPage /> },
        ],
      },
    ],
  },
];
