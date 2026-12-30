import Button from "@mui/material/Button";
import { Link, useSearchParams } from "react-router";

import { PageHeader } from "@/components/PageHeader";

import { OrderList } from "../orders/OrderList";
import { businessPath, foodOrderPath } from "./paths";

/** Food orders of all businesses, or of the one in the address. Administrators only look at them. */
export function FoodOrdersPage() {
  const businessId = useSearchParams()[0].get("businessId") ?? undefined;
  return (
    <>
      <PageHeader
        title="Food orders"
        description={
          businessId
            ? "The orders of one food business. Only its members work on them."
            : "The orders of all food businesses. Only their members work on them."
        }
        actions={
          businessId ? (
            <Button variant="outlined" component={Link} to={businessPath(businessId)}>
              Open the business
            </Button>
          ) : null
        }
      />
      <OrderList
        scope={{ kind: "admin", businessId }}
        showPayment
        pathOf={(order) => foodOrderPath(order.id)}
      />
    </>
  );
}
