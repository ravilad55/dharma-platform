import { InfoNotice } from "@/components/InfoNotice";
import { PageHeader } from "@/components/PageHeader";

import { ProductCatalogView } from "./ProductCatalogView";

export function ProductsPage() {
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
      <ProductCatalogView scope={{ kind: "admin" }} />
    </>
  );
}
