import { zodResolver } from "@hookform/resolvers/zod";
import MenuItem from "@mui/material/MenuItem";
import { useForm } from "react-hook-form";

import { FormTextField } from "@/components/FormTextField";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";

import { ChangeDialog, type CloseDialog } from "./ChangeDialog";
import { useFoodChange } from "./hooks";
import { options, outletKindLabels } from "./labels";
import { emptyToNull, outletFields, outletSchema, type OutletValues } from "./rules";
import type { FoodOutletCommon, FoodOutletInput } from "./types";

const newOutlet: OutletValues = {
  kind: "restaurant",
  name: "",
  description: "",
  contactPhone: "",
  addressLine1: "",
  addressLine2: "",
  city: "",
  state: "",
  postalCode: "",
  country: "IN",
  latitude: "",
  longitude: "",
  timeZoneId: "Asia/Kolkata",
};

function valuesOf({ kind, profile }: Pick<FoodOutletCommon, "kind" | "profile">): OutletValues {
  return {
    ...profile,
    kind,
    description: profile.description ?? "",
    addressLine2: profile.addressLine2 ?? "",
    latitude: profile.latitude?.toString() ?? "",
    longitude: profile.longitude?.toString() ?? "",
  };
}

const coordinate = (value: string) => (value === "" ? null : Number(value));

/** A new outlet, or the correction of the whole profile of one by an administrator. */
export function OutletDialog({
  outlet,
  run,
  onSaved,
  onClose,
}: {
  /** The outlet to correct. Its kind never changes. */
  outlet?: Pick<FoodOutletCommon, "kind" | "profile">;
  run: (input: FoodOutletInput) => Promise<{ id: string }>;
  onSaved: (id: string) => void;
  onClose: CloseDialog;
}) {
  const change = useFoodChange(run);
  const form = useForm<OutletValues>({
    resolver: zodResolver(outletSchema),
    defaultValues: outlet ? valuesOf(outlet) : newOutlet,
  });
  const submit = form.handleSubmit((values) =>
    change.mutate(
      {
        ...values,
        description: emptyToNull(values.description),
        addressLine2: emptyToNull(values.addressLine2),
        country: values.country.toUpperCase(),
        latitude: coordinate(values.latitude),
        longitude: coordinate(values.longitude),
      },
      {
        onSuccess: ({ id }) => onSaved(id),
        onError: (error) => applyServerFieldErrors(error, form.setError, outletFields),
      },
    ),
  );
  const text = (
    name: keyof OutletValues,
    label: string,
    props: { required?: boolean; type?: string; multiline?: boolean; helperText?: string } = {},
  ) => <FormTextField control={form.control} name={name} label={label} {...props} />;

  return (
    <ChangeDialog
      title={outlet ? `Correct ${outlet.profile.name}` : "New outlet"}
      submitLabel={outlet ? "Save changes" : "Create outlet"}
      change={change}
      creates={!outlet}
      onSubmit={submit}
      onClose={onClose}
    >
      <FormTextField
        control={form.control}
        name="kind"
        label="Kind"
        select
        required
        disabled={Boolean(outlet)}
        helperText={outlet ? "The kind of an outlet never changes." : "It cannot be changed later."}
      >
        {options(outletKindLabels).map(({ value, label }) => (
          <MenuItem key={value} value={value}>
            {label}
          </MenuItem>
        ))}
      </FormTextField>
      {text("name", "Name", { required: true })}
      {text("description", "Description", { multiline: true, helperText: "Optional." })}
      {text("contactPhone", "Contact phone", {
        required: true,
        type: "tel",
        helperText: "With country code, for example +919876543210.",
      })}
      {text("addressLine1", "Address", { required: true })}
      {text("addressLine2", "Address, second line")}
      {text("city", "City", { required: true })}
      {text("state", "State", { required: true })}
      {text("postalCode", "Postal code", { required: true })}
      {text("country", "Country code", {
        required: true,
        helperText: "Two letters, for example IN.",
      })}
      {text("latitude", "Latitude", { helperText: "Optional, together with the longitude." })}
      {text("longitude", "Longitude")}
      {text("timeZoneId", "Time zone", {
        required: true,
        helperText: "Opening hours and licences are read in this zone, for example Asia/Kolkata.",
      })}
    </ChangeDialog>
  );
}
