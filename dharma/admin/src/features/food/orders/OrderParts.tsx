import CancelIcon from "@mui/icons-material/CancelOutlined";
import DoneAllIcon from "@mui/icons-material/DoneAllOutlined";
import FiberNewIcon from "@mui/icons-material/FiberNewOutlined";
import HelpIcon from "@mui/icons-material/HelpOutlineOutlined";
import PackedIcon from "@mui/icons-material/Inventory2Outlined";
import TruckIcon from "@mui/icons-material/LocalShippingOutlined";
import SoupIcon from "@mui/icons-material/SoupKitchenOutlined";
import TaskAltIcon from "@mui/icons-material/TaskAltOutlined";
import TimerOffIcon from "@mui/icons-material/TimerOffOutlined";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Chip from "@mui/material/Chip";
import Typography from "@mui/material/Typography";
import type { UseQueryResult } from "@tanstack/react-query";
import type { ReactElement } from "react";

import { formatDateTime } from "@/features/shops/format";
import { colors } from "@/theme/tokens";

import { useServerNow } from "./hooks";
import { statusText } from "./labels";
import { elapsed, timeLeft } from "./rules";
import type { FoodOrderLine, FoodOrderStatus } from "./types";

type Look = [icon: ReactElement, background: string, text: string, border: string];
const refused: Look = [<CancelIcon />, colors.errorLight, "#B91C1C", colors.error];
const ready: Look = [<PackedIcon />, colors.warmCreamDark, colors.text, colors.textMuted];

/** As for retail orders: every state has words and an icon, and every pair of colours at least 4.5:1. */
const looks: Record<FoodOrderStatus, Look> = {
  placed: [<FiberNewIcon />, colors.saffronLight, "#7A4A05", colors.saffron],
  accepted: [<TaskAltIcon />, colors.white, colors.primary, colors.primary],
  preparing: [<SoupIcon />, "#F3DDE3", colors.primaryHover, "#F3DDE3"],
  ready_for_pickup: ready,
  ready_for_dispatch: ready,
  dispatched: [<TruckIcon />, colors.primary, colors.white, colors.primary],
  completed: [<DoneAllIcon />, colors.greenLight, "#2C6437", colors.green],
  rejected: refused,
  expired: [<TimerOffIcon />, colors.errorLight, "#B91C1C", colors.error],
  cancelled: refused,
};

export function FoodOrderStatusChip({ status }: { status: FoodOrderStatus }) {
  const [icon, background, color, border] = looks[status] ?? [
    <HelpIcon />,
    colors.white,
    colors.text,
    colors.border,
  ];
  return (
    <Chip
      size="small"
      icon={icon}
      label={statusText(status)}
      sx={{
        bgcolor: background,
        color,
        border: `1px solid ${border}`,
        fontWeight: 600,
        "& .MuiChip-icon": { color: "inherit" },
      }}
    />
  );
}

/** When the data of a query arrived, and what the clock of the server showed. */
export interface Clock {
  asOf: string;
  receivedAt: number;
}

/** Counts down. It is no live region: a screen reader must not read every second. */
export function TimeLeft({ until, clock }: { until: string; clock: Clock }) {
  const left = new Date(until).getTime() - useServerNow(clock.asOf, clock.receivedAt);
  return (
    <Typography
      component="span"
      variant="body2"
      sx={{ fontWeight: 700, color: left < 180_000 ? "error.main" : "text.primary" }}
    >
      {timeLeft(left)}
    </Typography>
  );
}

export function Elapsed({ since, clock }: { since: string; clock: Clock }) {
  const passed = useServerNow(clock.asOf, clock.receivedAt) - new Date(since).getTime();
  return <span>{elapsed(passed)}</span>;
}

/** Dishes as the kitchen needs them: how many, what size, with what. */
export function OrderLines({ items }: { items: FoodOrderLine[] }) {
  return (
    <Box component="ul" aria-label="Dishes" sx={{ m: 0, p: 0, listStyle: "none" }}>
      {items.map((line, index) => (
        <Box component="li" key={index} sx={{ py: 0.5, overflowWrap: "anywhere" }}>
          <Typography component="span" sx={{ fontWeight: 700 }}>
            {line.quantity} × {line.name}
            {line.sizeName ? ` (${line.sizeName})` : ""}
          </Typography>
          {line.addOns.length ? (
            <Typography variant="body2" sx={{ pl: 2 }}>
              With {line.addOns.map(({ name }) => name).join(", ")}
            </Typography>
          ) : null}
        </Box>
      ))}
    </Box>
  );
}

/** Data that could not be renewed stays, but it says how old it is. */
export function OutdatedNotice({ query }: { query: UseQueryResult<unknown> }) {
  if (!query.isError || query.data === undefined) return null;
  return (
    <Alert
      severity="warning"
      sx={{ mb: 2 }}
      action={
        <Button
          color="inherit"
          size="small"
          disabled={query.isFetching}
          onClick={() => void query.refetch({ cancelRefetch: false })}
        >
          Try again
        </Button>
      }
    >
      The orders could not be read again. This is from{" "}
      {formatDateTime(new Date(query.dataUpdatedAt).toISOString())}.
    </Alert>
  );
}
