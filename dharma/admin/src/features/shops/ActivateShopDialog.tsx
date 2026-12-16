import Alert from "@mui/material/Alert";
import Button from "@mui/material/Button";
import Stack from "@mui/material/Stack";
import Typography from "@mui/material/Typography";
import { useState } from "react";

import { getErrorCode, getErrorMessage, getFieldErrors } from "@/api/errors";
import { ConfirmDialog } from "@/components/ConfirmDialog";

import { describeOwner } from "./format";
import { useActivateShop, useReloadShop } from "./hooks";
import { activationReason, isStaleVersion } from "./rules";
import type { ShopRef } from "./types";
import { VersionConflictAlert } from "./VersionConflictAlert";

/**
 * Confirms an activation. The server records it with a fixed reason and checks a partner shop's
 * owner again at that moment; if the owner can no longer own a shop (409), the dialog says why and
 * offers to change the ownership instead.
 */
export function ActivateShopDialog({
  shop: initialShop,
  onClose,
  onChangeOwnership,
}: {
  shop: ShopRef;
  onClose: (notice?: string) => void;
  onChangeOwnership: (shop: ShopRef) => void;
}) {
  const [shop, setShop] = useState(initialShop);
  const activate = useActivateShop();
  const reload = useReloadShop();
  const stale = isStaleVersion(activate.error);
  const ownerRefused = getErrorCode(activate.error) === "owner_not_eligible";
  const ownerReason = ownerRefused ? getFieldErrors(activate.error).ownerUserId : undefined;

  const confirm = () =>
    activate.mutate(shop, { onSuccess: (saved) => onClose(`${saved.name} is now active.`) });
  const reloadLatest = () =>
    reload.mutate(shop.id, {
      onSuccess: (latest) => {
        if (latest.isActive) {
          onClose(`${latest.name} is already active.`);
          return;
        }
        setShop(latest);
        activate.reset();
      },
    });

  return (
    <ConfirmDialog
      open
      title="Activate shop?"
      confirmLabel="Activate"
      pending={activate.isPending || reload.isPending}
      error={stale || ownerRefused ? undefined : activate.error}
      onConfirm={confirm}
      onClose={() => onClose()}
      description={
        <Stack spacing={1.5} sx={{ overflowWrap: "break-word" }}>
          {stale ? (
            <VersionConflictAlert
              onReload={reloadLatest}
              reloading={reload.isPending}
              reloadError={reload.error}
            />
          ) : null}
          {ownerRefused ? (
            <Alert
              severity="error"
              role="alert"
              action={
                <Button color="inherit" size="small" onClick={() => onChangeOwnership(shop)}>
                  Change ownership
                </Button>
              }
            >
              {getErrorMessage(activate.error)}
              {ownerReason ? ` ${ownerReason}` : ""} The shop stays inactive.
            </Alert>
          ) : null}
          <Typography>
            Activate <strong>{shop.name}</strong>? Customers can then see and order its products
            that are active, approved and in an active category.
          </Typography>
          {shop.operatedBy === "partner" ? (
            <Typography>
              The owner, {describeOwner(shop)}, must have an active account and the Pooja shop owner
              role. This is checked when you activate.
              {shop.ownerIsActive === false
                ? " The owner's account is deactivated now, so the activation will be refused."
                : ""}
            </Typography>
          ) : null}
          <Typography variant="body2">
            The audit log records the standard reason “{activationReason.label}” (
            {activationReason.code}).
          </Typography>
        </Stack>
      }
    />
  );
}
