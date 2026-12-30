import { useParams } from "react-router";

import { useListAddress } from "../orders/hooks";
import { OrderDetail } from "../orders/OrderDetail";
import { ownOrdersPath } from "./paths";

/** One order for a member. What may be done with it says the server. */
export function MyFoodOrderPage() {
  const { outletId = "", orderId = "" } = useParams();
  const from = useListAddress();
  return (
    <OrderDetail
      key={orderId}
      orderId={orderId}
      outletId={outletId}
      listPath={`${ownOrdersPath}${from}`}
    />
  );
}
