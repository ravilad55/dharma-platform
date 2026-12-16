import type { Control, FieldPath } from "react-hook-form";

import { FormTextField } from "@/components/FormTextField";

import type { ShopProfileValues } from "./rules";

/** The shop's editable profile, shared by the create and edit forms. */
export function ShopProfileFields<TValues extends ShopProfileValues>({
  control,
}: {
  control: Control<TValues>;
}) {
  // Every form using these fields has the profile's fields under their own names.
  const field = (name: keyof ShopProfileValues) => name as FieldPath<TValues>;
  return (
    <>
      <FormTextField control={control} name={field("name")} label="Shop name" required />
      <FormTextField
        control={control}
        name={field("description")}
        label="Description"
        multiline
        minRows={2}
      />
      <FormTextField
        control={control}
        name={field("contactPhone")}
        label="Shop contact phone"
        type="tel"
        helperText="The shop's business number, with its area or country code."
      />
      <FormTextField
        control={control}
        name={field("contactEmail")}
        label="Shop contact email"
        type="email"
      />
      <FormTextField control={control} name={field("city")} label="City" />
    </>
  );
}
