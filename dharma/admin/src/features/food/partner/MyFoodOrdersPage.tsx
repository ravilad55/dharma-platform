import Button from "@mui/material/Button";
import { Link } from "react-router";

import { PageHeader } from "@/components/PageHeader";

import { useOwnFoodOutlets } from "../hooks";
import { OrderList } from "../orders/OrderList";
import type { PartnerFoodBusiness } from "../types";
import { PartnerBusinessGate } from "./PartnerBusinessGate";
import { kitchenPath, ownOrderPath } from "./paths";
import { useSelectedBusiness } from "./useSelectedBusiness";

/** The orders of every outlet that the member reaches. */
export function MyFoodOrdersPage() {
  const selection = useSelectedBusiness();
  const { selected } = selection;
  return (
    <>
      <PageHeader
        title="Orders"
        description={selected?.displayName}
        actions={
          selected ? (
            <Button variant="outlined" component={Link} to={kitchenPath(selected.id)}>
              Kitchen board
            </Button>
          ) : null
        }
      />
      <PartnerBusinessGate selection={selection}>
        {(business) => <Orders key={business.id} business={business} />}
      </PartnerBusinessGate>
    </>
  );
}

function Orders({ business }: { business: PartnerFoodBusiness }) {
  const outlets = useOwnFoodOutlets(business.id);
  return (
    <OrderList
      scope={{ kind: "partner", businessId: business.id }}
      outlets={(outlets.data ?? []).map(({ id, name }) => ({ id, name }))}
      showPayment={business.role !== "kitchen_staff"}
      pathOf={(order) => ownOrderPath(order.outletId, order.id)}
    />
  );
}
