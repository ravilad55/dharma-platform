import { zodResolver } from "@hookform/resolvers/zod";
import { useForm } from "react-hook-form";

import { FormTextField } from "@/components/FormTextField";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";

import { foodAdminApi } from "../api";
import { BusinessContactFields, BusinessNameFields } from "../BusinessFields";
import { ChangeDialog, type CloseDialog } from "../ChangeDialog";
import { useFoodChange } from "../hooks";
import {
  contactSchema,
  type ContactValues,
  emptyToNull,
  namesSchema,
  type NamesValues,
} from "../rules";
import type { AdminFoodBusiness } from "../types";

/** The names have a version of their own, separate from the rest of the business. */
export function NamesDialog({
  business: { id, names },
  onClose,
}: {
  business: AdminFoodBusiness;
  onClose: CloseDialog;
}) {
  const change = useFoodChange((input: NamesValues) =>
    foodAdminApi.rename({ id, version: names.version }, input),
  );
  const form = useForm<NamesValues>({
    resolver: zodResolver(namesSchema),
    defaultValues: { legalName: names.legalName, displayName: names.displayName },
  });
  return (
    <ChangeDialog
      title="Correct the names"
      submitLabel="Save names"
      change={change}
      onSubmit={form.handleSubmit((values) =>
        change.mutate(values, {
          onSuccess: () => onClose("The names were saved."),
          onError: (error) =>
            applyServerFieldErrors(error, form.setError, ["legalName", "displayName"]),
        }),
      )}
      onClose={onClose}
    >
      <BusinessNameFields>
        {(props) => <FormTextField control={form.control} {...props} />}
      </BusinessNameFields>
    </ChangeDialog>
  );
}

export function ContactDialog({
  business,
  onClose,
}: {
  business: AdminFoodBusiness;
  onClose: CloseDialog;
}) {
  const change = useFoodChange((values: ContactValues) =>
    foodAdminApi.updateContact(business, {
      contactPhone: values.contactPhone,
      contactEmail: emptyToNull(values.contactEmail),
      gstin: emptyToNull(values.gstin),
    }),
  );
  const { contact } = business;
  const form = useForm<ContactValues>({
    resolver: zodResolver(contactSchema),
    defaultValues: {
      contactPhone: contact.contactPhone,
      contactEmail: contact.contactEmail ?? "",
      gstin: contact.gstin ?? "",
    },
  });
  return (
    <ChangeDialog
      title="Correct contact and tax number"
      submitLabel="Save changes"
      change={change}
      onSubmit={form.handleSubmit((values) =>
        change.mutate(values, {
          onSuccess: () => onClose("Contact and tax number were saved."),
          onError: (error) =>
            applyServerFieldErrors(error, form.setError, ["contactPhone", "contactEmail", "gstin"]),
        }),
      )}
      onClose={onClose}
    >
      <BusinessContactFields>
        {(props) => <FormTextField control={form.control} {...props} />}
      </BusinessContactFields>
    </ChangeDialog>
  );
}
