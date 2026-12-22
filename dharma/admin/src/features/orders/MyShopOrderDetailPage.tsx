import Card from "@mui/material/Card";
import { useParams } from "react-router";

import { PageHeader } from "@/components/PageHeader";
import { ErrorState, TableSkeleton } from "@/components/StateViews";
import { useOwnedShops } from "@/features/catalog/hooks";

import { BackToOrders, OrderDetailView, OrderUnavailable } from "./OrderDetailView";

/** One order of a shop the caller owns. Another shop's order is not even asked for; the server would refuse it too. */
export function MyShopOrderDetailPage() {
  const { shopId = "", orderId = "" } = useParams();
  const shops = useOwnedShops();

  return (
    <>
      <BackToOrders listPath="/my-shop/orders" />
      {shops.data?.some((shop) => shop.id === shopId) ? (
        <OrderDetailView
          key={`${shopId}/${orderId}`}
          scope={{ kind: "shop", shopId }}
          orderId={orderId}
        />
      ) : (
        <>
          <PageHeader title="Order" />
          {shops.data ? (
            <OrderUnavailable />
          ) : (
            <Card>
              {shops.isError ? (
                <ErrorState error={shops.error} onRetry={() => void shops.refetch()} />
              ) : (
                <TableSkeleton label="Loading order" />
              )}
            </Card>
          )}
        </>
      )}
    </>
  );
}
