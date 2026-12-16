import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import FormControl from "@mui/material/FormControl";
import FormControlLabel from "@mui/material/FormControlLabel";
import FormLabel from "@mui/material/FormLabel";
import Radio from "@mui/material/Radio";
import RadioGroup from "@mui/material/RadioGroup";
import Typography from "@mui/material/Typography";
import { useState } from "react";
import { Controller, useForm, useWatch } from "react-hook-form";

import { FormDialog } from "@/components/FormDialog";

import { applyShopFieldErrors } from "./formErrors";
import { describeOwner, describeProducts, describeUser } from "./format";
import { useChangeShopOwnership, useReloadShop } from "./hooks";
import { OwnerPicker } from "./OwnerPicker";
import { isStaleVersion, ownershipSchema, type OwnershipValues } from "./rules";
import type { ShopOperatedBy, ShopRef } from "./types";
import { VersionConflictAlert } from "./VersionConflictAlert";

/** What the chosen operating type means for this shop. The server decides and records the same. */
type ChangeKind = "transfer" | "toDharma" | "toPartner";

function kindOf(current: ShopOperatedBy, next: ShopOperatedBy): ChangeKind {
  if (current === "dharma") return "toPartner";
  return next === "partner" ? "transfer" : "toDharma";
}

const submitLabels: Record<ChangeKind, string> = {
  transfer: "Transfer shop",
  toDharma: "Convert to Dharma shop",
  toPartner: "Convert to partner shop",
};

const initialValues: OwnershipValues = { operatedBy: "partner", owner: null };

/**
 * Changes who runs a shop: transfer to another owner, or conversion between a partner shop and a
 * Dharma shop. Every rule (an eligible new owner, none for a Dharma shop) is enforced by the
 * server's ownership endpoint; the form only collects the choice and explains its consequences.
 */
export function OwnershipDialog({
  shop: initialShop,
  onClose,
}: {
  shop: ShopRef;
  onClose: (notice?: string) => void;
}) {
  const [shop, setShop] = useState(initialShop);
  const change = useChangeShopOwnership();
  const reload = useReloadShop();
  const form = useForm<OwnershipValues>({
    resolver: (values, context, options) =>
      zodResolver(ownershipSchema(values.operatedBy, shop.ownerUserId))(values, context, options),
    defaultValues: initialValues,
  });
  const operatedBy = useWatch({ control: form.control, name: "operatedBy" });
  const owner = useWatch({ control: form.control, name: "owner" });
  const kind = kindOf(shop.operatedBy, operatedBy);
  const currentOwner = describeOwner(shop);
  const chosenOwner = owner ? describeUser(owner) : undefined;
  const nextOwner = chosenOwner ?? "the new owner";
  const stale = isStaleVersion(change.error);

  const submit = form.handleSubmit((values) =>
    change.mutate(
      {
        shop,
        input: {
          operatedBy: values.operatedBy,
          ownerUserId: values.operatedBy === "partner" ? (values.owner?.id ?? null) : null,
        },
      },
      {
        onSuccess: (saved) =>
          onClose(
            kind === "toDharma"
              ? `${saved.name} is now run by Dharma.`
              : kind === "transfer"
                ? `${saved.name} was transferred to ${nextOwner}.`
                : `${saved.name} is now a partner shop owned by ${nextOwner}.`,
          ),
        onError: (error) => applyShopFieldErrors(error, form.setError, ["operatedBy"], "owner"),
      },
    ),
  );

  const reloadLatest = () =>
    reload.mutate(shop.id, {
      onSuccess: (latest) => {
        // The shop may have a different owner or operating type now, so the choice starts over.
        setShop(latest);
        change.reset();
        form.reset(initialValues);
      },
    });

  return (
    <FormDialog
      open
      title={`Change ownership of ${shop.name}`}
      submitLabel={submitLabels[kind]}
      pending={change.isPending}
      submitDisabled={reload.isPending}
      error={stale ? undefined : change.error}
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
      <Typography>
        {shop.operatedBy === "dharma"
          ? "Now: run by Dharma administrators, without an owner. Choose a partner owner to convert it to a partner shop."
          : `Now: partner shop owned by ${currentOwner}.`}
      </Typography>
      {shop.operatedBy === "partner" ? (
        <Controller
          name="operatedBy"
          control={form.control}
          render={({ field, fieldState }) => (
            <FormControl component="fieldset" error={Boolean(fieldState.error)}>
              <FormLabel component="legend">What should change?</FormLabel>
              <RadioGroup
                name={field.name}
                value={field.value}
                onBlur={field.onBlur}
                onChange={(_, next) => {
                  field.onChange(next);
                  form.clearErrors("owner");
                }}
              >
                <FormControlLabel
                  value="partner"
                  control={<Radio slotProps={{ input: { ref: field.ref } }} />}
                  label="Transfer to another partner owner"
                />
                <FormControlLabel
                  value="dharma"
                  control={<Radio />}
                  label="Convert to a Dharma shop, without an owner"
                />
              </RadioGroup>
            </FormControl>
          )}
        />
      ) : null}
      {operatedBy === "partner" ? (
        <Controller
          name="owner"
          control={form.control}
          render={({ field, fieldState }) => (
            <OwnerPicker
              label="New owner"
              value={field.value}
              onChange={field.onChange}
              onBlur={field.onBlur}
              inputRef={field.ref}
              error={fieldState.error?.message}
              excludedUserId={shop.ownerUserId}
            />
          )}
        />
      ) : null}
      <Alert severity="warning" role="note" aria-live="polite">
        {kind === "transfer"
          ? `${currentOwner} will stop managing this shop, and ${nextOwner} will manage it and its products in the portal.`
          : kind === "toDharma"
            ? `${currentOwner} will stop managing this shop. Dharma administrators will run it.`
            : `${chosenOwner ?? "The new owner"} will manage this shop and its products in the portal.`}{" "}
        Its {describeProducts(shop.productCount)}, and its carts and orders, stay with the shop. The
        shop stays {shop.isActive ? "active" : "inactive"}.
      </Alert>
    </FormDialog>
  );
}
