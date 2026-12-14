import Box from "@mui/material/Box";
import Tooltip from "@mui/material/Tooltip";
import type { ReactElement, ReactNode } from "react";

import type { PortalRole } from "@/features/auth/roles";

import { usePermission } from "./usePermission";

/** Renders children only for users with one of the allowed roles. */
export function PermissionGate({
  allowed,
  children,
  fallback = null,
}: {
  allowed: readonly PortalRole[];
  children: ReactNode;
  fallback?: ReactNode;
}) {
  return usePermission(allowed) ? children : fallback;
}

/**
 * Wraps an action control (button, menu item) and disables it with an explanation when it is not
 * permitted, either because of the user's roles or a business rule (`blockedReason`). Children must
 * accept a `disabled` prop.
 */
export function PermissionAction({
  allowed,
  blockedReason,
  children,
}: {
  allowed: readonly PortalRole[];
  blockedReason?: string;
  children: (disabled: boolean) => ReactElement;
}) {
  const permitted = usePermission(allowed);
  const reason = !permitted ? "You do not have permission to do this." : blockedReason;
  if (!reason) return children(false);
  return (
    <Tooltip title={reason}>
      {/* Disabled buttons do not fire events, so the tooltip needs a focusable wrapper. */}
      <Box component="span" tabIndex={0} aria-label={reason} sx={{ display: "inline-flex" }}>
        {children(true)}
      </Box>
    </Tooltip>
  );
}
