import Alert from "@mui/material/Alert";
import AlertTitle from "@mui/material/AlertTitle";
import Box from "@mui/material/Box";
import Stack from "@mui/material/Stack";
import Typography from "@mui/material/Typography";
import { Fragment, type ReactNode, useId } from "react";

import { formatDateTime, formatQuantity, stockStatusLabel, unitLabel, unitPlural } from "./format";
import { StockStatusChip } from "./StockStatusChip";
import type { InventoryDetail, InventoryItem } from "./types";

function QuantityTile({
  label,
  value,
  unit,
  caption,
}: {
  label: string;
  value: number;
  unit: string;
  caption: string;
}) {
  const labelId = useId();
  return (
    <Box
      component="section"
      aria-labelledby={labelId}
      sx={{ border: 1, borderColor: "divider", borderRadius: 2, p: 2, minWidth: 0 }}
    >
      <Typography id={labelId} variant="body2" color="text.secondary" sx={{ fontWeight: 600 }}>
        {label}
      </Typography>
      <Typography variant="h2" component="p" sx={{ mt: 0.5 }}>
        {formatQuantity(value)}
        <Typography component="span" variant="body2" color="text.secondary" sx={{ ml: 0.75 }}>
          {unit}
        </Typography>
      </Typography>
      <Typography variant="body2" color="text.secondary">
        {caption}
      </Typography>
    </Box>
  );
}

function DetailList({ items }: { items: { label: string; value: ReactNode }[] }) {
  return (
    <Box
      component="dl"
      sx={{
        m: 0,
        display: "grid",
        gridTemplateColumns: { xs: "1fr", sm: "180px 1fr" },
        columnGap: 2,
        rowGap: { xs: 0.5, sm: 1 },
      }}
    >
      {items.map(({ label, value }) => (
        <Fragment key={label}>
          <Typography component="dt" variant="body2" color="text.secondary">
            {label}
          </Typography>
          <Typography component="dd" sx={{ m: 0, mb: { xs: 1, sm: 0 }, overflowWrap: "anywhere" }}>
            {value}
          </Typography>
        </Fragment>
      ))}
    </Box>
  );
}

/** What the reported status means, for the states that need attention. */
function StatusNotice({ item }: { item: InventoryItem }) {
  const units = unitPlural(item.unit);
  switch (item.stockStatus) {
    case "out_of_stock":
      return (
        <Alert severity="warning" role="note">
          <AlertTitle>{stockStatusLabel(item.stockStatus)}</AlertTitle>
          No {units} are available.
          {item.onHand !== null && item.onHand > 0
            ? ` The ${formatQuantity(item.onHand)} on hand are all reserved.`
            : ""}
        </Alert>
      );
    case "low_stock":
      return (
        <Alert severity="warning" role="note">
          <AlertTitle>{stockStatusLabel(item.stockStatus)}</AlertTitle>
          {item.lowStockThreshold !== null
            ? `Available stock is at or below the warning threshold of ${formatQuantity(item.lowStockThreshold)} ${units}.`
            : "Available stock is low."}
        </Alert>
      );
    case "shortage":
      return (
        <Alert severity="error" role="note">
          <AlertTitle>{stockStatusLabel(item.stockStatus)}</AlertTitle>
          Some reserved {units} are missing and wait for a decision.
        </Alert>
      );
    default:
      return null;
  }
}

/**
 * Current stock of one product, read-only. Quantities are shown only when the server reports them:
 * a product without opening stock is "Not configured", never 0.
 */
export function InventoryOverview({ detail }: { detail: InventoryDetail }) {
  const { item } = detail;

  if (item.stockStatus === "not_configured" || item.onHand === null || item.unit === null) {
    return (
      <Stack spacing={2}>
        <Box sx={{ display: "flex", alignItems: "center", gap: 1 }}>
          <Typography variant="body2" color="text.secondary">
            Inventory
          </Typography>
          <StockStatusChip status={item.stockStatus} />
        </Box>
        <Alert severity="info" role="note">
          <AlertTitle>Not configured</AlertTitle>
          No opening stock has been set for this product, so its stock is unknown. Opening stock
          must be configured before the product can take part in inventory-managed purchasing.
        </Alert>
      </Stack>
    );
  }

  const unit = unitPlural(item.unit);
  return (
    <Stack spacing={2.5}>
      <Box sx={{ display: "flex", alignItems: "center", gap: 1 }}>
        <Typography variant="body2" color="text.secondary">
          Inventory
        </Typography>
        <StockStatusChip status={item.stockStatus} />
      </Box>

      <StatusNotice item={item} />

      <Box
        sx={{
          display: "grid",
          gap: 1.5,
          gridTemplateColumns: { xs: "1fr", sm: "repeat(3, minmax(0, 1fr))" },
        }}
      >
        <QuantityTile label="On hand" value={item.onHand} unit={unit} caption="Units in the shop" />
        {item.reserved !== null ? (
          <QuantityTile
            label="Reserved"
            value={item.reserved}
            unit={unit}
            caption="Held for open orders"
          />
        ) : null}
        {item.available !== null ? (
          <QuantityTile
            label="Available"
            value={item.available}
            unit={unit}
            caption="On hand minus reserved"
          />
        ) : null}
        {item.shortage !== null && item.shortage > 0 ? (
          <QuantityTile
            label="Shortage"
            value={item.shortage}
            unit={unit}
            caption="Reserved but missing"
          />
        ) : null}
      </Box>

      <DetailList
        items={[
          { label: "Inventory unit", value: unitLabel(item.unit) },
          {
            label: "Low-stock threshold",
            value:
              item.lowStockThreshold !== null ? (
                `${formatQuantity(item.lowStockThreshold)} ${unit}`
              ) : (
                <Typography component="span" color="text.secondary">
                  No warning set
                </Typography>
              ),
          },
          {
            label: "Last stock change",
            value: item.updatedAtUtc ? formatDateTime(item.updatedAtUtc) : "Not recorded",
          },
          {
            label: "Inventory version",
            value: (
              <Typography
                component="span"
                variant="body2"
                sx={{ fontFamily: "monospace" }}
                data-testid="inventory-version"
              >
                {item.version ?? "None"}
              </Typography>
            ),
          },
        ]}
      />
    </Stack>
  );
}
