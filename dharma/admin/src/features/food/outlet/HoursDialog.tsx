import { zodResolver } from "@hookform/resolvers/zod";
import DeleteOutlineIcon from "@mui/icons-material/DeleteOutlined";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import IconButton from "@mui/material/IconButton";
import MenuItem from "@mui/material/MenuItem";
import Typography from "@mui/material/Typography";
import { useFieldArray, useForm } from "react-hook-form";

import { FormTextField } from "@/components/FormTextField";

import { ChangeDialog, type CloseDialog } from "../ChangeDialog";
import { useFoodChange } from "../hooks";
import { dayLabels, days, options, sortedByDay } from "../labels";
import { hoursSchema, type HoursValues } from "../rules";
import type { FoodOutlet, FoodPeriod } from "../types";

const time = { htmlInput: { step: 60 }, inputLabel: { shrink: true } };

/** Always the whole week: what is not in the list is closed. */
export function HoursDialog({
  outlet,
  run,
  onClose,
}: {
  outlet: FoodOutlet;
  run: (periods: FoodPeriod[]) => Promise<unknown>;
  onClose: CloseDialog;
}) {
  const change = useFoodChange(run);
  const form = useForm<HoursValues>({
    resolver: zodResolver(hoursSchema),
    defaultValues: { periods: sortedByDay(outlet.outlet.hours ?? []) },
  });
  const { fields, append, remove } = useFieldArray({ control: form.control, name: "periods" });
  const submit = form.handleSubmit(({ periods }) =>
    change.mutate(periods, { onSuccess: () => onClose("The opening hours were saved.") }),
  );
  return (
    <ChangeDialog
      title="Opening hours"
      submitLabel="Save opening hours"
      change={change}
      onSubmit={submit}
      onClose={onClose}
    >
      <Typography variant="body2" color="text.secondary">
        Times are in the time zone of the outlet ({outlet.outlet.profile.timeZoneId}). A closing
        time at or before the opening time is on the next day.
      </Typography>
      {fields.map((field, index) => (
        <Box
          key={field.id}
          role="group"
          aria-label={`Opening period ${index + 1}`}
          sx={{ display: "flex", flexWrap: "wrap", gap: 1, alignItems: "flex-start" }}
        >
          <Box sx={{ flex: "2 1 130px" }}>
            <FormTextField
              control={form.control}
              name={`periods.${index}.day`}
              label="Day"
              size="small"
              select
            >
              {options(dayLabels).map(({ value, label }) => (
                <MenuItem key={value} value={value}>
                  {label}
                </MenuItem>
              ))}
            </FormTextField>
          </Box>
          <Box sx={{ flex: "1 1 110px" }}>
            <FormTextField
              control={form.control}
              name={`periods.${index}.opensAt`}
              label="Opens"
              type="time"
              size="small"
              slotProps={time}
            />
          </Box>
          <Box sx={{ flex: "1 1 110px" }}>
            <FormTextField
              control={form.control}
              name={`periods.${index}.closesAt`}
              label="Closes"
              type="time"
              size="small"
              slotProps={time}
            />
          </Box>
          <IconButton
            aria-label={`Remove opening period ${index + 1}`}
            onClick={() => remove(index)}
          >
            <DeleteOutlineIcon />
          </IconButton>
        </Box>
      ))}
      <Box sx={{ display: "flex", flexWrap: "wrap", gap: 1 }}>
        <Button
          variant="outlined"
          onClick={() => append({ day: "monday", opensAt: "", closesAt: "" })}
        >
          Add a period
        </Button>
        {fields.length === 0 ? (
          <Button
            variant="outlined"
            onClick={() => append(days.map((day) => ({ day, opensAt: "", closesAt: "" })))}
          >
            Add all seven days
          </Button>
        ) : null}
      </Box>
    </ChangeDialog>
  );
}
