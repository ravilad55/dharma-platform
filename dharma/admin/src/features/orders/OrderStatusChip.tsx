import AutorenewIcon from "@mui/icons-material/AutorenewOutlined";
import CancelIcon from "@mui/icons-material/CancelOutlined";
import DoneAllIcon from "@mui/icons-material/DoneAllOutlined";
import HelpIcon from "@mui/icons-material/HelpOutlineOutlined";
import HourglassIcon from "@mui/icons-material/HourglassEmptyOutlined";
import PackedIcon from "@mui/icons-material/Inventory2Outlined";
import TruckIcon from "@mui/icons-material/LocalShippingOutlined";
import TaskAltIcon from "@mui/icons-material/TaskAltOutlined";
import Chip from "@mui/material/Chip";
import type { ReactElement } from "react";

import { colors } from "@/theme/tokens";

import { statusLabel } from "./format";
import { OrderStatus, type OrderStatusCode } from "./types";

interface StatusLook {
  icon: ReactElement;
  background: string;
  text: string;
  border: string;
}

/**
 * Each status has its own icon and words, so none depends on its colour. The texts are darker shades of the brand colours
 * where these are too light on their background: every pair has a contrast of at least 4.5:1.
 */
const looks = new Map<OrderStatusCode, StatusLook>([
  [
    OrderStatus.Pending,
    {
      icon: <HourglassIcon />,
      background: colors.saffronLight,
      text: "#7A4A05",
      border: colors.saffron,
    },
  ],
  [
    OrderStatus.Confirmed,
    {
      icon: <TaskAltIcon />,
      background: colors.white,
      text: colors.primary,
      border: colors.primary,
    },
  ],
  [
    OrderStatus.Processing,
    {
      icon: <AutorenewIcon />,
      background: "#F3DDE3",
      text: colors.primaryHover,
      border: "#F3DDE3",
    },
  ],
  [
    OrderStatus.ReadyForDelivery,
    {
      icon: <PackedIcon />,
      background: colors.warmCreamDark,
      text: colors.text,
      border: colors.textMuted,
    },
  ],
  [
    OrderStatus.OutForDelivery,
    {
      icon: <TruckIcon />,
      background: colors.primary,
      text: colors.white,
      border: colors.primary,
    },
  ],
  [
    OrderStatus.Delivered,
    {
      icon: <DoneAllIcon />,
      background: colors.greenLight,
      text: "#2C6437",
      border: colors.green,
    },
  ],
  [
    OrderStatus.Cancelled,
    {
      icon: <CancelIcon />,
      background: colors.errorLight,
      text: "#B91C1C",
      border: colors.error,
    },
  ],
]);

const unknownLook: StatusLook = {
  icon: <HelpIcon />,
  background: colors.white,
  text: colors.text,
  border: colors.border,
};

export function OrderStatusChip({ status }: { status: OrderStatusCode }) {
  const look = looks.get(status) ?? unknownLook;
  return (
    <Chip
      size="small"
      icon={look.icon}
      label={statusLabel(status)}
      sx={{
        bgcolor: look.background,
        color: look.text,
        border: `1px solid ${look.border}`,
        fontWeight: 600,
        "& .MuiChip-icon": { color: "inherit" },
      }}
    />
  );
}
