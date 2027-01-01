import type { RouteObject } from "react-router";

import { AccessControlPage } from "@/features/access-control/AccessControlPage";
import { LoginPage } from "@/features/auth/LoginPage";
import {
  RequireAuth,
  RequireFoodPartner,
  RequirePanditPartner,
  RequireRole,
} from "@/features/auth/guards";
import { PortalRole } from "@/features/auth/roles";
import { CategoriesPage } from "@/features/catalog/CategoriesPage";
import { MyShopProductsPage } from "@/features/catalog/MyShopProductsPage";
import { ProductsPage } from "@/features/catalog/ProductsPage";
import { NotFoundPage } from "@/features/errors/NotFoundPage";
import { FoodBusinessDetailPage } from "@/features/food/admin/FoodBusinessDetailPage";
import { FoodBusinessesPage } from "@/features/food/admin/FoodBusinessesPage";
import { FoodMenuPage } from "@/features/food/admin/FoodMenuPage";
import { FoodOrderPage } from "@/features/food/admin/FoodOrderPage";
import { FoodOrdersPage } from "@/features/food/admin/FoodOrdersPage";
import { FoodOutletPage } from "@/features/food/admin/FoodOutletPage";
import { MyFoodBusinessPage } from "@/features/food/partner/MyFoodBusinessPage";
import { MyFoodMenuPage } from "@/features/food/partner/MyFoodMenuPage";
import { MyFoodOrderPage } from "@/features/food/partner/MyFoodOrderPage";
import { MyFoodOrdersPage } from "@/features/food/partner/MyFoodOrdersPage";
import { MyFoodOutletPage } from "@/features/food/partner/MyFoodOutletPage";
import { MyFoodOutletsPage } from "@/features/food/partner/MyFoodOutletsPage";
import { MyKitchenPage } from "@/features/food/partner/MyKitchenPage";
import { MyShopOrderDetailPage } from "@/features/orders/MyShopOrderDetailPage";
import { MyShopOrdersPage } from "@/features/orders/MyShopOrdersPage";
import { OrderDetailPage } from "@/features/orders/OrderDetailPage";
import { OrdersPage } from "@/features/orders/OrdersPage";
import { MyPanditPage } from "@/features/pandits/MyPanditPage";
import { PanditDetailPage } from "@/features/pandits/PanditDetailPage";
import { PanditsPage } from "@/features/pandits/PanditsPage";
import { MySchedulePage, PanditAvailabilityPage } from "@/features/pandits/schedule/SchedulePages";
import { PlannedModulePage } from "@/features/planned/PlannedModulePage";
import { PoojaCategoriesPage } from "@/features/poojas/PoojaCategoriesPage";
import { PoojaDetailPage } from "@/features/poojas/PoojaDetailPage";
import { EditPoojaPage, NewPoojaPage } from "@/features/poojas/PoojaEditorPage";
import { PoojasPage } from "@/features/poojas/PoojasPage";
import { ShopsPage } from "@/features/shops/ShopsPage";
import { AdminLayout } from "@/layout/AdminLayout";

import { HomePage } from "./HomePage";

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
          { index: true, element: <HomePage /> },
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
                <PanditsPage />
              </RequireRole>
            ),
          },
          {
            path: "pandits/:panditId",
            element: (
              <RequireRole allowed={admin}>
                <PanditDetailPage />
              </RequireRole>
            ),
          },
          {
            path: "pandits/:panditId/availability",
            element: (
              <RequireRole allowed={admin}>
                <PanditAvailabilityPage />
              </RequireRole>
            ),
          },
          {
            path: "partner/pandit",
            element: (
              <RequirePanditPartner>
                <MyPanditPage />
              </RequirePanditPartner>
            ),
          },
          {
            path: "partner/pandit/schedule",
            element: (
              <RequirePanditPartner>
                <MySchedulePage />
              </RequirePanditPartner>
            ),
          },
          {
            path: "poojas",
            element: (
              <RequireRole allowed={admin}>
                <PoojasPage />
              </RequireRole>
            ),
          },
          {
            path: "poojas/new",
            element: (
              <RequireRole allowed={admin}>
                <NewPoojaPage />
              </RequireRole>
            ),
          },
          {
            path: "poojas/:poojaId",
            element: (
              <RequireRole allowed={admin}>
                <PoojaDetailPage />
              </RequireRole>
            ),
          },
          {
            path: "poojas/:poojaId/edit",
            element: (
              <RequireRole allowed={admin}>
                <EditPoojaPage />
              </RequireRole>
            ),
          },
          {
            path: "pooja-categories",
            element: (
              <RequireRole allowed={admin}>
                <PoojaCategoriesPage />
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
                <OrdersPage />
              </RequireRole>
            ),
          },
          {
            path: "orders/:orderId",
            element: (
              <RequireRole allowed={admin}>
                <OrderDetailPage />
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
                <MyShopOrdersPage />
              </RequireRole>
            ),
          },
          {
            path: "my-shop/orders/:shopId/:orderId",
            element: (
              <RequireRole allowed={shopOwner}>
                <MyShopOrderDetailPage />
              </RequireRole>
            ),
          },
          {
            path: "food/businesses",
            element: (
              <RequireRole allowed={admin}>
                <FoodBusinessesPage />
              </RequireRole>
            ),
          },
          {
            path: "food/businesses/:businessId",
            element: (
              <RequireRole allowed={admin}>
                <FoodBusinessDetailPage />
              </RequireRole>
            ),
          },
          {
            path: "food/businesses/:businessId/outlets/:outletId",
            element: (
              <RequireRole allowed={admin}>
                <FoodOutletPage />
              </RequireRole>
            ),
          },
          {
            path: "food/businesses/:businessId/outlets/:outletId/menu",
            element: (
              <RequireRole allowed={admin}>
                <FoodMenuPage />
              </RequireRole>
            ),
          },
          {
            path: "food/orders",
            element: (
              <RequireRole allowed={admin}>
                <FoodOrdersPage />
              </RequireRole>
            ),
          },
          {
            path: "food/orders/:orderId",
            element: (
              <RequireRole allowed={admin}>
                <FoodOrderPage />
              </RequireRole>
            ),
          },
          {
            path: "partner/food/business",
            element: (
              <RequireFoodPartner>
                <MyFoodBusinessPage />
              </RequireFoodPartner>
            ),
          },
          {
            path: "partner/food/outlets",
            element: (
              <RequireFoodPartner>
                <MyFoodOutletsPage />
              </RequireFoodPartner>
            ),
          },
          {
            path: "partner/food/outlets/:outletId",
            element: (
              <RequireFoodPartner>
                <MyFoodOutletPage />
              </RequireFoodPartner>
            ),
          },
          {
            path: "partner/food/outlets/:outletId/menu",
            element: (
              <RequireFoodPartner>
                <MyFoodMenuPage />
              </RequireFoodPartner>
            ),
          },
          {
            path: "partner/food/orders",
            element: (
              <RequireFoodPartner>
                <MyFoodOrdersPage />
              </RequireFoodPartner>
            ),
          },
          {
            path: "partner/food/kitchen",
            element: (
              <RequireFoodPartner>
                <MyKitchenPage />
              </RequireFoodPartner>
            ),
          },
          {
            path: "partner/food/orders/:outletId/:orderId",
            element: (
              <RequireFoodPartner>
                <MyFoodOrderPage />
              </RequireFoodPartner>
            ),
          },
          { path: "*", element: <NotFoundPage /> },
        ],
      },
    ],
  },
];
