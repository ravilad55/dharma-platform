import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import Chip from "@mui/material/Chip";
import MenuItem from "@mui/material/MenuItem";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { useId } from "react";
import { Link, useSearchParams } from "react-router";

import { normalizeApiError } from "@/api/errors";
import { PageHeader } from "@/components/PageHeader";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";

import { bringIntoView } from "../bringIntoView";
import { useFoodChange, useOwnFoodOutlets } from "../hooks";
import { foodOrderApi } from "../orders/api";
import { useKitchen } from "../orders/hooks";
import { fulfilmentLabels, stepDone, stepLabels } from "../orders/labels";
import {
  type Clock,
  Elapsed,
  FoodOrderStatusChip,
  OrderLines,
  OutdatedNotice,
  TimeLeft,
} from "../orders/OrderParts";
import { kitchenColumns, kitchenSteps, stepFailure } from "../orders/rules";
import type { FoodOrderStep, KitchenOrder } from "../orders/types";
import type { PartnerFoodBusiness } from "../types";
import { useNotice } from "../useNotice";
import { PartnerBusinessGate } from "./PartnerBusinessGate";
import { ownOrderPath, ownOrdersPath } from "./paths";
import { useSelectedBusiness } from "./useSelectedBusiness";

/** What one kitchen has to cook now. It shows no customer and no amount, whoever looks at it. */
export function MyKitchenPage() {
  const selection = useSelectedBusiness();
  const { selected } = selection;
  return (
    <>
      <PageHeader
        title="Kitchen"
        description={selected?.displayName}
        actions={
          selected ? (
            <Button
              variant="outlined"
              component={Link}
              to={`${ownOrdersPath}?business=${encodeURIComponent(selected.id)}`}
            >
              All orders
            </Button>
          ) : null
        }
      />
      <PartnerBusinessGate selection={selection}>
        {(business) => <Kitchens key={business.id} business={business} />}
      </PartnerBusinessGate>
    </>
  );
}

/** Which outlet: the one of the address, but only if the server listed it for this account. */
function Kitchens({ business }: { business: PartnerFoodBusiness }) {
  const [params, setParams] = useSearchParams();
  const outlets = useOwnFoodOutlets(business.id);
  if (outlets.isPending) return <TableSkeleton label="Loading your outlets" />;
  if (outlets.isError) {
    return <ErrorState error={outlets.error} onRetry={() => void outlets.refetch()} />;
  }
  const own = outlets.data.filter(({ isArchived }) => !isArchived);
  if (own.length === 0) {
    return <EmptyState title="No kitchen" message="No outlet is assigned to you." />;
  }
  const selected = own.find(({ id }) => id === params.get("outlet")) ?? own[0]!;
  return (
    <>
      {own.length > 1 ? (
        <TextField
          label="Outlet"
          select
          size="small"
          value={selected.id}
          onChange={(event) => setParams({ business: business.id, outlet: event.target.value })}
          sx={{ maxWidth: 480, mb: 2 }}
        >
          {own.map(({ id, name }) => (
            <MenuItem key={id} value={id}>
              {name}
            </MenuItem>
          ))}
        </TextField>
      ) : null}
      <Board key={selected.id} outletId={selected.id} />
    </>
  );
}

function Board({ outletId }: { outletId: string }) {
  const query = useKitchen(outletId);
  const { notice, notify } = useNotice();
  const change = useFoodChange(({ order, step }: { order: KitchenOrder; step: FoodOrderStep }) =>
    foodOrderApi.step({ id: order.id, version: order.version, outletId }, step),
  );
  const isRefused = [401, 403, 404].includes(normalizeApiError(query.error).status ?? 0);
  const board = isRefused ? undefined : query.data;
  if (!board) {
    return query.isPending ? (
      <TableSkeleton label="Loading the kitchen" />
    ) : (
      <ErrorState
        title="Could not load the kitchen"
        error={query.error}
        onRetry={() => void query.refetch()}
      />
    );
  }
  const clock: Clock = { asOf: board.asOf, receivedAt: query.dataUpdatedAt };
  return (
    <>
      <OutdatedNotice query={query} />
      {change.error ? (
        <Alert ref={bringIntoView} severity="error" sx={{ mb: 2 }} onClose={() => change.reset()}>
          Order {change.variables?.order.reference}: {stepFailure(change.error)}
        </Alert>
      ) : null}
      {board.isComplete ? null : (
        <Alert severity="info" role="note" sx={{ mb: 2 }}>
          Only the oldest {board.orders.length} orders are shown here.
        </Alert>
      )}
      <Box
        sx={{
          display: "grid",
          gap: 2,
          alignItems: "start",
          gridTemplateColumns: { xs: "minmax(0, 1fr)", md: "repeat(3, minmax(0, 1fr))" },
        }}
      >
        {kitchenColumns.map(({ title, statuses }) => (
          <Column
            key={title}
            title={title}
            orders={board.orders.filter(({ status }) => statuses.includes(status))}
            clock={clock}
            outletId={outletId}
            isLocked={change.isPending || query.isError}
            onStep={(order, step) =>
              change.mutate(
                { order, step },
                { onSuccess: () => notify(`Order ${order.reference} ${stepDone[step]}.`) },
              )
            }
          />
        ))}
      </Box>
      {notice}
    </>
  );
}

function Column({
  title,
  orders,
  clock,
  outletId,
  isLocked,
  onStep,
}: {
  title: string;
  orders: KitchenOrder[];
  clock: Clock;
  outletId: string;
  isLocked: boolean;
  onStep: (order: KitchenOrder, step: FoodOrderStep) => void;
}) {
  const id = useId();
  return (
    <Box component="section" aria-labelledby={id} sx={{ minWidth: 0 }}>
      <Typography id={id} variant="h2" sx={{ mb: 1 }}>
        {title} ({orders.length})
      </Typography>
      {orders.length === 0 ? (
        <Typography color="text.secondary">Nothing here.</Typography>
      ) : (
        <Box component="ul" sx={{ m: 0, p: 0, listStyle: "none", display: "grid", gap: 2 }}>
          {orders.map((order) => (
            <Card
              key={order.id}
              component="li"
              aria-label={`Order ${order.reference}`}
              sx={{ p: 2, display: "grid", gap: 1.5, minWidth: 0 }}
            >
              <Box sx={{ display: "flex", flexWrap: "wrap", gap: 1, alignItems: "center" }}>
                <Typography sx={{ fontWeight: 700, flex: "1 1 auto", overflowWrap: "anywhere" }}>
                  {order.reference}
                </Typography>
                <FoodOrderStatusChip status={order.status} />
              </Box>
              <Box sx={{ display: "flex", flexWrap: "wrap", gap: 1, alignItems: "center" }}>
                <Chip size="small" variant="outlined" label={fulfilmentLabels[order.fulfilment]} />
                <Typography component="span" variant="body2">
                  Waiting for <Elapsed since={order.receivedAt} clock={clock} />
                </Typography>
                {order.acceptBefore ? <TimeLeft until={order.acceptBefore} clock={clock} /> : null}
              </Box>
              <OrderLines items={order.items} />
              <Box sx={{ display: "flex", flexWrap: "wrap", gap: 1 }}>
                {order.steps
                  .filter((step) => kitchenSteps.includes(step))
                  .map((step) => (
                    <Button
                      key={step}
                      variant="contained"
                      disabled={isLocked}
                      aria-label={`${stepLabels[step]}: order ${order.reference}`}
                      onClick={() => onStep(order, step)}
                    >
                      {stepLabels[step]}
                    </Button>
                  ))}
                <Button
                  component={Link}
                  to={ownOrderPath(outletId, order.id)}
                  aria-label={`Open order ${order.reference}`}
                >
                  Open
                </Button>
              </Box>
            </Card>
          ))}
        </Box>
      )}
    </Box>
  );
}
