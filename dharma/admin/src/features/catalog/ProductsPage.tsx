import { useLocation, useSearchParams } from "react-router";

import { InfoNotice } from "@/components/InfoNotice";
import { PageHeader } from "@/components/PageHeader";

import { ProductCatalogView } from "./ProductCatalogView";

const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/**
 * Every shop's products. A link such as `/catalog/products?shopId=<shop id>` (from the Shops page)
 * opens it filtered to that shop; the shop's name, for the filter, can come with the navigation.
 * Anything that is not a shop id is ignored.
 */
export function ProductsPage() {
  const [searchParams] = useSearchParams();
  const { state } = useLocation() as { state: { shopName?: unknown } | null };
  const requested = searchParams.get("shopId") ?? "";
  const shopId = guid.test(requested) ? requested.toLowerCase() : undefined;
  const shopName = typeof state?.shopName === "string" ? state.shopName : undefined;

  return (
    <>
      <PageHeader
        title="Products"
        description="Pooja Samagri products of every shop, in every state."
      />
      <InfoNotice>
        Products created or changed by shop owners wait for your review. Customers only see products
        that are active, available, approved, and in an active category and shop.
      </InfoNotice>
      <ProductCatalogView
        key={shopId ?? "all"}
        scope={{ kind: "admin" }}
        initialShopId={shopId}
        initialShopName={shopName}
      />
    </>
  );
}
