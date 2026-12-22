import Card from "@mui/material/Card";
import MenuItem from "@mui/material/MenuItem";
import TextField from "@mui/material/TextField";
import { useSearchParams } from "react-router";

import { PageHeader } from "@/components/PageHeader";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";
import { useOwnedShops } from "@/features/catalog/hooks";

import { OrderListView } from "./OrderListView";

/**
 * A shop owner's orders. Only the shops the server reports as the caller's can be chosen; the choice is kept in the page
 * address, so that it is still there after looking at an order.
 */
export function MyShopOrdersPage() {
  const shops = useOwnedShops();
  const [params, setParams] = useSearchParams();

  const ownedShops = shops.data ?? [];
  const shop =
    ownedShops.find((candidate) => candidate.id === params.get("shopId")) ?? ownedShops[0];

  const choose = (shopId: string) => {
    const next = new URLSearchParams(params);
    next.set("shopId", shopId);
    next.delete("page");
    setParams(next);
  };

  return (
    <>
      <PageHeader title="My shop orders" description="Follow and fulfil the orders of your shop." />
      {shops.isPending ? (
        <Card>
          <TableSkeleton label="Loading your shops" rows={2} />
        </Card>
      ) : shops.isError ? (
        <Card>
          <ErrorState error={shops.error} onRetry={() => void shops.refetch()} />
        </Card>
      ) : !shop ? (
        <Card>
          <EmptyState
            title="No shop yet"
            message="Your account does not own a shop. Contact Dharma support to set one up."
          />
        </Card>
      ) : (
        <>
          {ownedShops.length > 1 ? (
            <TextField
              select
              size="small"
              label="Shop"
              value={shop.id}
              onChange={(event) => choose(event.target.value)}
              sx={{ mb: 2, maxWidth: 360, display: "flex" }}
            >
              {ownedShops.map((owned) => (
                <MenuItem key={owned.id} value={owned.id}>
                  {owned.name}
                </MenuItem>
              ))}
            </TextField>
          ) : null}
          <OrderListView
            key={shop.id}
            scope={{ kind: "shop", shopId: shop.id }}
            detailPath={(order) =>
              `/my-shop/orders/${encodeURIComponent(shop.id)}/${encodeURIComponent(order.id)}`
            }
          />
        </>
      )}
    </>
  );
}
