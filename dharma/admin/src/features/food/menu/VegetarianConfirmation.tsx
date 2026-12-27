import Checkbox from "@mui/material/Checkbox";
import FormControl from "@mui/material/FormControl";
import FormControlLabel from "@mui/material/FormControlLabel";
import FormHelperText from "@mui/material/FormHelperText";
import { type Ref, useId } from "react";

/** The partner's own statement. It is recorded with the person and the time, and given anew each time. */
export function VegetarianConfirmation({
  label,
  checked,
  onChange,
  error,
  inputRef,
}: {
  label: string;
  checked: boolean;
  onChange: (checked: boolean) => void;
  error?: string;
  inputRef?: Ref<HTMLInputElement>;
}) {
  const helpId = useId();
  return (
    <FormControl error={Boolean(error)}>
      <FormControlLabel
        required
        label={label}
        control={
          <Checkbox
            checked={checked}
            onChange={(_, next) => onChange(next)}
            slotProps={{
              input: { ref: inputRef, "aria-describedby": helpId, "aria-invalid": Boolean(error) },
            }}
          />
        }
      />
      <FormHelperText id={helpId}>
        {error ??
          "This is your statement as the partner. Your account and the time are recorded; Dharma does not certify it."}
      </FormHelperText>
    </FormControl>
  );
}
