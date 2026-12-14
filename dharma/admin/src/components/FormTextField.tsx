import TextField, { type TextFieldProps } from "@mui/material/TextField";
import { type Control, Controller, type FieldPath, type FieldValues } from "react-hook-form";

type FormTextFieldProps<TValues extends FieldValues> = Omit<
  TextFieldProps,
  "name" | "value" | "onChange" | "onBlur" | "error"
> & {
  name: FieldPath<TValues>;
  control: Control<TValues>;
};

/** MUI text field bound to React Hook Form; shows the field's validation message as helper text. */
export function FormTextField<TValues extends FieldValues>({
  name,
  control,
  helperText,
  ...props
}: FormTextFieldProps<TValues>) {
  return (
    <Controller
      name={name}
      control={control}
      render={({ field, fieldState }) => (
        <TextField
          {...props}
          {...field}
          value={field.value ?? ""}
          inputRef={field.ref}
          error={Boolean(fieldState.error)}
          helperText={fieldState.error?.message ?? helperText}
        />
      )}
    />
  );
}
