import Alert from "@mui/material/Alert";
import FormControl from "@mui/material/FormControl";
import FormControlLabel from "@mui/material/FormControlLabel";
import FormHelperText from "@mui/material/FormHelperText";
import FormLabel from "@mui/material/FormLabel";
import Radio from "@mui/material/Radio";
import RadioGroup from "@mui/material/RadioGroup";
import Typography from "@mui/material/Typography";
import { type ComponentProps, useId } from "react";
import { type Control, Controller, type FieldPath, type FieldValues } from "react-hook-form";

import { FormTextField } from "@/components/FormTextField";

import { formatQuantity } from "./format";
import { SummaryList } from "./StockChangeDialog";
import { inventoryLimits } from "./stockRules";

/** Text input for whole numbers: a numeric keyboard on phones, no spinner, no locale parsing. */
const wholeNumberInput = {
  htmlInput: { inputMode: "numeric", pattern: "[0-9]*", autoComplete: "off" },
} as const;

export function WholeNumberField<TValues extends FieldValues>(
  props: Omit<ComponentProps<typeof FormTextField<TValues>>, "slotProps">,
) {
  return <FormTextField {...props} fullWidth slotProps={wholeNumberInput} />;
}

/** Text input for a whole number with an optional sign. No numeric keyboard: most of them lack a minus key. */
const signedWholeNumberInput = {
  htmlInput: { inputMode: "text", pattern: "[+\\-]?[0-9]*", autoComplete: "off" },
} as const;

export function SignedWholeNumberField<TValues extends FieldValues>(
  props: Omit<ComponentProps<typeof FormTextField<TValues>>, "slotProps">,
) {
  return <FormTextField {...props} fullWidth slotProps={signedWholeNumberInput} />;
}

export interface Choice {
  value: string;
  label: string;
  /** A short explanation under the label. */
  description?: string;
}

/**
 * A required choice among a few options, as radio buttons in a labelled group: reachable with Tab and the arrow
 * keys, and read out with its legend. Nothing is preselected.
 */
export function ChoiceField<TValues extends FieldValues>({
  control,
  name,
  legend,
  choices,
  helperText,
  row = false,
}: {
  control: Control<TValues>;
  name: FieldPath<TValues>;
  legend: string;
  choices: readonly Choice[];
  helperText: string;
  row?: boolean;
}) {
  const legendId = useId();
  return (
    <Controller
      name={name}
      control={control}
      render={({ field, fieldState }) => (
        <FormControl component="fieldset" required error={Boolean(fieldState.error)}>
          <FormLabel component="legend" id={legendId}>
            {legend}
          </FormLabel>
          <RadioGroup
            aria-labelledby={legendId}
            row={row}
            name={field.name}
            value={field.value}
            onBlur={field.onBlur}
            onChange={(_, next) => field.onChange(next)}
          >
            {choices.map((choice, index) => (
              <FormControlLabel
                key={choice.value}
                value={choice.value}
                control={
                  <Radio slotProps={index === 0 ? { input: { ref: field.ref } } : undefined} />
                }
                label={
                  choice.description ? (
                    <span>
                      {choice.label}
                      <Typography
                        component="span"
                        variant="body2"
                        color="text.secondary"
                        sx={{ display: "block" }}
                      >
                        {choice.description}
                      </Typography>
                    </span>
                  ) : (
                    choice.label
                  )
                }
                sx={choice.description ? { alignItems: "flex-start", mb: 0.5 } : undefined}
              />
            ))}
          </RadioGroup>
          <FormHelperText>{fieldState.error?.message ?? helperText}</FormHelperText>
        </FormControl>
      )}
    />
  );
}

/**
 * The stock as last read, for the forms that remove or correct units: on hand, the part reserved for orders, and
 * what is available. Reserved units can never be removed by a stock change.
 */
export function StockFigures({
  onHand,
  reserved,
  available,
  units,
}: {
  onHand: number;
  reserved: number | null;
  available: number | null;
  units: string;
}) {
  const reservedUnits = reserved ?? 0;
  return (
    <Alert severity="info" role="note" icon={false} aria-label="Current stock">
      <Typography variant="subtitle2" component="p" sx={{ mb: 0.5 }}>
        Current stock (as last read)
      </Typography>
      <SummaryList
        rows={[
          { label: "On hand", value: `${formatQuantity(onHand)} ${units}` },
          {
            label: "Reserved for orders",
            value: `${formatQuantity(reservedUnits)} ${units}`,
          },
          {
            label: "Available",
            value: `${formatQuantity(available ?? onHand - reservedUnits)} ${units}`,
          },
        ]}
      />
    </Alert>
  );
}

/**
 * The note of a stock change. In a partner-operated shop an administrator must write one, because the
 * owner reads it; anyone else may leave it empty. It is kept in the ledger for good, so contact details
 * are refused.
 */
export function NoteField<TValues extends FieldValues>({
  control,
  name,
  required,
  requirementUnknown,
}: {
  control: Control<TValues>;
  name: FieldPath<TValues>;
  required: boolean;
  requirementUnknown: boolean;
}) {
  return (
    <FormTextField
      control={control}
      name={name}
      label={required ? "Note" : "Note (optional)"}
      required={required}
      multiline
      minRows={2}
      fullWidth
      helperText={
        requirementUnknown
          ? `Required in shops run by a partner. At most ${inventoryLimits.note} characters, no phone numbers or email addresses.`
          : `At most ${inventoryLimits.note} characters. No phone numbers or email addresses: notes are kept permanently.`
      }
    />
  );
}

/** Shown to an administrator changing the stock of a partner-operated shop (doc 28 §11). */
export function PartnerShopNotice() {
  return (
    <Alert severity="warning" role="note">
      This shop is run by a partner. The shop owner will see this change and your note.
    </Alert>
  );
}
