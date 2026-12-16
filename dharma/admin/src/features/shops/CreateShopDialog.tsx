import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import FormControl from "@mui/material/FormControl";
import FormControlLabel from "@mui/material/FormControlLabel";
import FormLabel from "@mui/material/FormLabel";
import Radio from "@mui/material/Radio";
import RadioGroup from "@mui/material/RadioGroup";
import { Controller, useForm, useWatch } from "react-hook-form";

import { FormDialog } from "@/components/FormDialog";

import { applyShopFieldErrors } from "./formErrors";
import { useCreateShop } from "./hooks";
import { OwnerPicker } from "./OwnerPicker";
import { type CreateShopValues, createShopSchema, shopProfileFields } from "./rules";
import { ShopProfileFields } from "./ShopProfileFields";

/**
 * Creates a shop. Who runs it decides whether an owner is chosen; the server requires an eligible
 * owner for a partner shop and refuses one for a Dharma shop. Every shop starts inactive, and this
 * form cannot activate it.
 */
export function CreateShopDialog({ onClose }: { onClose: (notice?: string) => void }) {
  const create = useCreateShop();
  const form = useForm<CreateShopValues>({
    resolver: (values, context, options) =>
      zodResolver(createShopSchema(values.operatedBy))(values, context, options),
    defaultValues: {
      name: "",
      operatedBy: "partner",
      owner: null,
      description: "",
      contactPhone: "",
      contactEmail: "",
      city: "",
    },
  });
  const operatedBy = useWatch({ control: form.control, name: "operatedBy" });

  const submit = form.handleSubmit((values) =>
    create.mutate(
      {
        name: values.name,
        operatedBy: values.operatedBy,
        ownerUserId: values.operatedBy === "partner" ? (values.owner?.id ?? null) : null,
        description: values.description || null,
        contactPhone: values.contactPhone || null,
        contactEmail: values.contactEmail || null,
        city: values.city || null,
      },
      {
        onSuccess: (created) =>
          onClose(`${created.name} was created. It stays inactive until you activate it.`),
        onError: (error) =>
          applyShopFieldErrors(error, form.setError, [...shopProfileFields, "operatedBy"], "owner"),
      },
    ),
  );

  return (
    <FormDialog
      open
      title="New shop"
      submitLabel="Create shop"
      pending={create.isPending}
      error={create.error}
      onSubmit={submit}
      onClose={() => onClose()}
    >
      <Alert severity="info" role="note">
        New shops start inactive. Customers see a shop&apos;s products only after you activate it.
      </Alert>
      <Controller
        name="operatedBy"
        control={form.control}
        render={({ field, fieldState }) => (
          <FormControl component="fieldset" error={Boolean(fieldState.error)}>
            <FormLabel component="legend">Operating type</FormLabel>
            <RadioGroup
              name={field.name}
              value={field.value}
              onBlur={field.onBlur}
              onChange={(_, next) => {
                field.onChange(next);
                if (next === "dharma") form.setValue("owner", null);
                form.clearErrors("owner");
              }}
            >
              <FormControlLabel
                value="partner"
                control={<Radio slotProps={{ input: { ref: field.ref } }} />}
                label="Partner shop, run by a shop owner"
              />
              <FormControlLabel
                value="dharma"
                control={<Radio />}
                label="Dharma shop, run by Dharma administrators without an owner"
              />
            </RadioGroup>
          </FormControl>
        )}
      />
      {operatedBy === "partner" ? (
        <Controller
          name="owner"
          control={form.control}
          render={({ field, fieldState }) => (
            <OwnerPicker
              value={field.value}
              onChange={field.onChange}
              onBlur={field.onBlur}
              inputRef={field.ref}
              error={fieldState.error?.message}
            />
          )}
        />
      ) : null}
      <ShopProfileFields control={form.control} />
    </FormDialog>
  );
}
