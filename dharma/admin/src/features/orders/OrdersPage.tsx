import { PageHeader } from "@/components/PageHeader";

import { OrderListView } from "./OrderListView";
import type { OrderScope } from "./types";

const scope: OrderScope = { kind: "admin" };

/** Administrators: the orders of every shop. */
export function OrdersPage() {
  return (
    <>
      <PageHeader title="Orders" description="Follow and fulfil the orders of every shop." />
      <OrderListView
        scope={scope}
        detailPath={(order) => `/orders/${encodeURIComponent(order.id)}`}
      />
    </>
  );
}
