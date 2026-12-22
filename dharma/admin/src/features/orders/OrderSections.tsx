import Box from "@mui/material/Box";
import Card from "@mui/material/Card";
import Table from "@mui/material/Table";
import TableBody from "@mui/material/TableBody";
import TableCell from "@mui/material/TableCell";
import TableContainer from "@mui/material/TableContainer";
import TableHead from "@mui/material/TableHead";
import TableRow from "@mui/material/TableRow";
import Typography from "@mui/material/Typography";
import { Fragment, type ReactNode, useId } from "react";

import { formatMoney } from "@/features/catalog/format";
import { actorLabel } from "@/features/inventory/format";
import { formatDateTime } from "@/features/shops/format";

import { historyReasonLabel, statusLabel } from "./format";
import { type OrderDelivery, type OrderDetail, type OrderScope, OrderStatus } from "./types";

function Section({ title, children }: { title: string; children: ReactNode }) {
  const titleId = useId();
  return (
    <Card component="section" aria-labelledby={titleId} sx={{ p: 2.5 }}>
      <Typography id={titleId} variant="h3" component="h2" sx={{ mb: 1.5 }}>
        {title}
      </Typography>
      {children}
    </Card>
  );
}

function DetailList({ items }: { items: { label: string; value: string | null }[] }) {
  return (
    <Box
      component="dl"
      sx={{
        m: 0,
        display: "grid",
        gridTemplateColumns: { xs: "1fr", sm: "120px minmax(0, 1fr)" },
        columnGap: 2,
        rowGap: { xs: 0.5, sm: 1 },
      }}
    >
      {items.map(({ label, value }) => (
        <Fragment key={label}>
          <Typography component="dt" variant="body2" color="text.secondary" sx={{ pt: 0.25 }}>
            {label}
          </Typography>
          <Typography
            component="dd"
            color={value ? undefined : "text.secondary"}
            sx={{ m: 0, mb: { xs: 1, sm: 0 }, overflowWrap: "anywhere", whiteSpace: "pre-line" }}
          >
            {value || "Not given"}
          </Typography>
        </Fragment>
      ))}
    </Box>
  );
}

function joinPresent(parts: (string | null)[], separator: string): string {
  return parts.filter((part) => part?.trim()).join(separator);
}

/** The address as stored, without the lines that are missing. */
function addressText(delivery: OrderDelivery): string {
  const place = joinPresent([delivery.city, delivery.state], ", ");
  return joinPresent(
    [
      delivery.addressLine1,
      delivery.addressLine2,
      joinPresent([place, delivery.postalCode], " "),
      delivery.country,
    ],
    "\n",
  );
}

function ItemsTable({ order }: { order: OrderDetail }) {
  return (
    <TableContainer>
      <Table size="small" aria-label="Ordered items">
        <TableHead>
          <TableRow>
            <TableCell>Product</TableCell>
            <TableCell align="right">Quantity</TableCell>
            <TableCell align="right">Unit price</TableCell>
            <TableCell align="right">Line total</TableCell>
          </TableRow>
        </TableHead>
        <TableBody>
          {order.items.map((item) => (
            <TableRow key={item.productId}>
              <TableCell sx={{ overflowWrap: "anywhere" }}>
                <Typography variant="body2" sx={{ fontWeight: 600 }}>
                  {item.productName}
                </Typography>
                {item.sku ? (
                  <Typography variant="caption" color="text.secondary">
                    SKU {item.sku}
                  </Typography>
                ) : null}
              </TableCell>
              <TableCell align="right">{item.quantity}</TableCell>
              <TableCell align="right">{formatMoney(item.unitPrice, order.currency)}</TableCell>
              <TableCell align="right">{formatMoney(item.lineTotal, order.currency)}</TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
    </TableContainer>
  );
}

const totalStyle = {
  mt: 1,
  pt: 1.5,
  borderTop: 1,
  borderColor: "divider",
  fontSize: "1.125rem",
  fontWeight: 700,
  color: "primary.main",
} as const;

function PriceBreakdown({ order }: { order: OrderDetail }) {
  const money = (amount: number) => formatMoney(amount, order.currency);
  const rows = [
    { label: "Subtotal", value: money(order.subtotal) },
    { label: "Tax", value: money(order.taxAmount) },
    {
      label: "Discount",
      value:
        order.discountAmount > 0
          ? `\u2212${money(order.discountAmount)}`
          : money(order.discountAmount),
    },
    { label: "Delivery charge", value: money(order.deliveryCharge) },
    { label: "Total", value: money(order.total) },
  ];
  return (
    <Box component="dl" sx={{ m: 0 }}>
      {rows.map(({ label, value }) => (
        <Box
          key={label}
          sx={{
            display: "flex",
            justifyContent: "space-between",
            gap: 2,
            py: 0.75,
            ...(label === "Total" ? totalStyle : {}),
          }}
        >
          <dt>{label}</dt>
          <Box component="dd" sx={{ m: 0 }}>
            {value}
          </Box>
        </Box>
      ))}
    </Box>
  );
}

function StatusHistory({ order, viewer }: { order: OrderDetail; viewer: "admin" | "shop" }) {
  if (order.history.length === 0) {
    return <Typography color="text.secondary">No status changes are recorded.</Typography>;
  }
  return (
    <Box component="ol" aria-label="Status changes" sx={{ m: 0, p: 0, listStyle: "none" }}>
      {order.history.map((entry, index) => {
        const reason = historyReasonLabel(entry.reason);
        return (
          <Box
            component="li"
            key={`${entry.occurredAtUtc}-${index}`}
            sx={{ borderLeft: 2, borderColor: "secondary.main", pl: 2, pb: 1.5 }}
          >
            <Typography sx={{ fontWeight: 600 }}>
              {entry.fromStatus === null
                ? `Placed (${statusLabel(entry.toStatus)})`
                : `${statusLabel(entry.fromStatus)} to ${statusLabel(entry.toStatus)}`}
            </Typography>
            <Typography variant="body2" color="text.secondary">
              {formatDateTime(entry.occurredAtUtc)} · {actorLabel(entry.actor, viewer)}
              {reason ? ` · ${reason}` : ""}
            </Typography>
          </Box>
        );
      })}
    </Box>
  );
}

function Column({ children }: { children: ReactNode }) {
  return <Box sx={{ display: "grid", gap: 2, minWidth: 0 }}>{children}</Box>;
}

/** Everything the server sent about one order. What is missing is said to be missing. */
export function OrderSections({ scope, order }: { scope: OrderScope; order: OrderDetail }) {
  const { delivery } = order;
  const orderFacts = [
    { label: "Number", value: order.orderNumber },
    { label: "Placed", value: formatDateTime(order.createdAtUtc) },
    { label: "Last updated", value: formatDateTime(order.updatedAtUtc) },
  ];
  if (order.status === OrderStatus.Pending) {
    orderFacts.push({
      label: "Confirm by",
      value: order.confirmBeforeUtc ? formatDateTime(order.confirmBeforeUtc) : "No deadline",
    });
  }

  return (
    <Box
      sx={{
        display: "grid",
        gap: 2,
        alignItems: "start",
        gridTemplateColumns: { xs: "minmax(0, 1fr)", lg: "minmax(0, 3fr) minmax(0, 2fr)" },
      }}
    >
      <Column>
        <Section title="Items">
          <ItemsTable order={order} />
        </Section>
        <Section title="Price">
          <PriceBreakdown order={order} />
        </Section>
        <Section title="Status history">
          <StatusHistory order={order} viewer={scope.kind} />
        </Section>
      </Column>
      <Column>
        <Section title="Order">
          <DetailList items={orderFacts} />
        </Section>
        <Section title="Customer and delivery">
          {delivery ? (
            <DetailList
              items={[
                { label: "Name", value: delivery.contactName },
                { label: "Phone", value: delivery.contactPhone },
                { label: "Address", value: addressText(delivery) },
              ]}
            />
          ) : (
            <Typography color="text.secondary">
              No delivery details are stored with this order.
            </Typography>
          )}
        </Section>
        <Section title="Shop">
          <DetailList items={[{ label: "Name", value: order.shopName }]} />
        </Section>
      </Column>
    </Box>
  );
}
