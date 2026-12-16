import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import MenuItem from "@mui/material/MenuItem";
import { useState } from "react";
import { useForm, useWatch } from "react-hook-form";

import { FormDialog } from "@/components/FormDialog";
import { FormTextField } from "@/components/FormTextField";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";

import { describeProducts } from "./format";
import { useDeactivateShop, useReloadShop } from "./hooks";
import {
  deactivationReasons,
  deactivationSchema,
  type DeactivationValues,
  isStaleVersion,
  shopLimits,
} from "./rules";
import type { ShopDeactivationReason, ShopRef } from "./types";
import { VersionConflictAlert } from "./VersionConflictAlert";

/**
 * Takes a shop offline with a reason code and an optional explanation, both kept in the audit log.
 * The server refuses contact details in the explanation; its message appears on the field.
 */
export function DeactivateShopDialog({
  shop: initialShop,
  onClose,
}: {
  shop: ShopRef;
  onClose: (notice?: string) => void;
}) {
  const [shop, setShop] = useState(initialShop);
  const deactivate = useDeactivateShop();
  const reload = useReloadShop();
  const form = useForm<DeactivationValues>({
    resolver: zodResolver(deactivationSchema),
    defaultValues: { reason: "", explanation: "" },
  });
  const explanation = useWatch({ control: form.control, name: "explanation" });
  const stale = isStaleVersion(deactivate.error);

  const submit = form.handleSubmit((values) =>
    deactivate.mutate(
      {
        shop,
        input: {
          // The schema accepts only the listed reason codes.
          reason: values.reason as ShopDeactivationReason,
          explanation: values.explanation || null,
        },
      },
      {
        onSuccess: (saved) => onClose(`${saved.name} is now inactive.`),
        onError: (error) =>
          applyServerFieldErrors(error, form.setError, ["reason", "explanation"] as const),
      },
    ),
  );

  const reloadLatest = () =>
    reload.mutate(shop.id, {
      onSuccess: (latest) => {
        if (!latest.isActive) {
          onClose(`${latest.name} is already inactive.`);
          return;
        }
        setShop(latest);
        deactivate.reset();
      },
    });

  return (
    <FormDialog
      open
      title={`Deactivate ${shop.name}`}
      submitLabel="Deactivate shop"
      tone="danger"
      pending={deactivate.isPending}
      submitDisabled={reload.isPending}
      error={stale ? undefined : deactivate.error}
      onSubmit={submit}
      onClose={() => onClose()}
    >
      {stale ? (
        <VersionConflictAlert
          onReload={reloadLatest}
          reloading={reload.isPending}
          reloadError={reload.error}
        />
      ) : null}
      <Alert severity="warning" role="note">
        While this shop is inactive:
        <Box component="ul" sx={{ m: 0, pl: 2.5 }}>
          <li>customers cannot see its products or add them to a cart;</li>
          <li>checkout refuses its products that are already in a cart;</li>
          <li>its {describeProducts(shop.productCount)}, its carts and its orders are kept.</li>
        </Box>
        You can activate it again later.
      </Alert>
      <FormTextField
        control={form.control}
        name="reason"
        label="Reason"
        select
        required
        helperText="Recorded in the audit log."
      >
        {deactivationReasons.map((reason) => (
          <MenuItem key={reason.value} value={reason.value}>
            {reason.label}
          </MenuItem>
        ))}
      </FormTextField>
      <FormTextField
        control={form.control}
        name="explanation"
        label="Explanation (optional)"
        multiline
        minRows={3}
        helperText={`Recorded in the audit log. Leave out phone numbers and email addresses. ${explanation.length} of ${shopLimits.explanation} characters.`}
      />
    </FormDialog>
  );
}
