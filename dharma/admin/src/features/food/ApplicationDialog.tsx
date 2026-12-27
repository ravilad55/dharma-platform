import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import { Controller, useForm } from "react-hook-form";
import { z } from "zod";

import { FormTextField } from "@/components/FormTextField";
import type { AdminUser } from "@/features/access-control/types";
import { applyShopFieldErrors } from "@/features/shops/formErrors";
import { OwnerPicker } from "@/features/shops/OwnerPicker";

import { ChangeDialog, type CloseDialog } from "./ChangeDialog";
import { BusinessContactFields, BusinessNameFields } from "./BusinessFields";
import { useFoodChange } from "./hooks";
import { applicationFields, applicationSchema, emptyToNull } from "./rules";
import type { FoodApplicationInput, FoodContact, FoodNames } from "./types";

/** A rejected application that a new one follows. It stays as it is; the new one starts from its data. */
export type PreviousApplication = FoodNames & { id: string; contact: FoodContact };

/**
 * An application for a food business. An administrator enters it for an existing account, which becomes
 * its first owner; an owner enters one for another business and becomes its owner. Nobody is registered.
 */
export function ApplicationDialog({
  chooseOwner,
  previous,
  run,
  onCreated,
  onClose,
}: {
  chooseOwner: boolean;
  previous?: PreviousApplication;
  run: (input: FoodApplicationInput, ownerUserId: string | null) => Promise<{ id: string }>;
  onCreated: (id: string) => void;
  onClose: CloseDialog;
}) {
  const change = useFoodChange(
    ({ input, ownerUserId }: { input: FoodApplicationInput; ownerUserId: string | null }) =>
      run(input, ownerUserId),
  );
  const schema = applicationSchema.extend({
    owner: z
      .custom<AdminUser | null>()
      .refine((owner) => !chooseOwner || Boolean(owner), "Choose the account of the first owner."),
  });
  const form = useForm<z.infer<typeof schema>>({
    resolver: zodResolver(schema),
    defaultValues: {
      legalName: previous?.legalName ?? "",
      displayName: previous?.displayName ?? "",
      contactPhone: previous?.contact.contactPhone ?? "",
      contactEmail: previous?.contact.contactEmail ?? "",
      gstin: previous?.contact.gstin ?? "",
      owner: null,
    },
  });
  const submit = form.handleSubmit((values) =>
    change.mutate(
      {
        input: {
          legalName: values.legalName,
          displayName: values.displayName,
          contactPhone: values.contactPhone,
          contactEmail: emptyToNull(values.contactEmail),
          gstin: emptyToNull(values.gstin),
          previousBusinessId: previous?.id ?? null,
        },
        ownerUserId: values.owner?.id ?? null,
      },
      {
        onSuccess: ({ id }) => onCreated(id),
        onError: (error) =>
          applyShopFieldErrors(
            error,
            form.setError,
            applicationFields,
            chooseOwner ? "owner" : undefined,
          ),
      },
    ),
  );

  return (
    <ChangeDialog
      title={previous ? "New application after a rejection" : "New food business application"}
      submitLabel="Create application"
      change={change}
      creates
      onSubmit={submit}
      onClose={onClose}
    >
      <Alert severity="info" role="note">
        {chooseOwner
          ? "The chosen account becomes the first owner. The business waits for approval, and no account is created here."
          : "You become the owner of this business. A Dharma administrator reviews the application."}
      </Alert>
      {chooseOwner ? (
        <Controller
          name="owner"
          control={form.control}
          render={({ field, fieldState }) => (
            <OwnerPicker
              anyAccount
              label="First owner"
              value={field.value}
              onChange={field.onChange}
              onBlur={field.onBlur}
              inputRef={field.ref}
              error={fieldState.error?.message}
            />
          )}
        />
      ) : null}
      <BusinessNameFields>
        {(props) => <FormTextField control={form.control} {...props} />}
      </BusinessNameFields>
      <BusinessContactFields>
        {(props) => <FormTextField control={form.control} {...props} />}
      </BusinessContactFields>
    </ChangeDialog>
  );
}
