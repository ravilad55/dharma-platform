import Button from "@mui/material/Button";
import { Link, useParams } from "react-router";

import { OrderDetail } from "../orders/OrderDetail";
import { useListAddress } from "../orders/hooks";
import { foodOrdersPath, outletPath } from "./paths";

/** One food order, to look at. */
export function FoodOrderPage() {
  const { orderId = "" } = useParams();
  const from = useListAddress();
  return (
    <OrderDetail
      key={orderId}
      orderId={orderId}
      outletId={null}
      listPath={`${foodOrdersPath}${from}`}
      extra={(order) => (
        <Button
          size="small"
          component={Link}
          to={outletPath(order.businessId, order.outletId)}
          sx={{ mb: 2 }}
        >
          Open the outlet
        </Button>
      )}
    />
  );
}
