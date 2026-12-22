import { useParams } from "react-router";

import { BackToOrders, OrderDetailView } from "./OrderDetailView";
import type { OrderScope } from "./types";

const scope: OrderScope = { kind: "admin" };

/** Administrators: one order of any shop. */
export function OrderDetailPage() {
  const { orderId = "" } = useParams();
  return (
    <>
      <BackToOrders listPath="/orders" />
      <OrderDetailView key={orderId} scope={scope} orderId={orderId} />
    </>
  );
}
