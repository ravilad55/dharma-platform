import Card from "@mui/material/Card";
import MenuItem from "@mui/material/MenuItem";
import TextField from "@mui/material/TextField";
import { useState } from "react";

import { InfoNotice } from "@/components/InfoNotice";
import { PageHeader } from "@/components/PageHeader";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";

import { useOwnedShops } from "./hooks";
import { ProductCatalogView } from "./ProductCatalogView";

/** A shop owner's products. Only the shops the server reports as the caller's can be chosen. */
export function MyShopProductsPage() {
  const shops = useOwnedShops();
  const [chosenShopId, setChosenShopId] = useState<string | null>(null);

  const ownedShops = shops.data ?? [];
  const shop = ownedShops.find((candidate) => candidate.id === chosenShopId) ?? ownedShops[0];

  return (
    <>
      <PageHeader title="My shop products" description="Manage the products of the shop you own." />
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
          <InfoNotice>
            New products, and changes to the name, description, category or image of approved
            products, are reviewed by Dharma before customers see them.
            {shop.isActive ? "" : " This shop is inactive, so customers cannot see its products."}
          </InfoNotice>
          {ownedShops.length > 1 ? (
            <TextField
              select
              size="small"
              label="Shop"
              value={shop.id}
              onChange={(event) => setChosenShopId(event.target.value)}
              sx={{ mb: 2, minWidth: 280 }}
            >
              {ownedShops.map((owned) => (
                <MenuItem key={owned.id} value={owned.id}>
                  {owned.name}
                </MenuItem>
              ))}
            </TextField>
          ) : null}
          <ProductCatalogView key={shop.id} scope={{ kind: "shop", shopId: shop.id }} />
        </>
      )}
    </>
  );
}
