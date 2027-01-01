import TextField from "@mui/material/TextField";

/**
 * A clock time in steps of 15 minutes. A list of the device instead of a time field, because a time field does not know
 * 24:00, the end of a day.
 */
export function TimeSelect({
  label,
  value,
  times,
  error,
  describedBy,
  onChange,
}: {
  label: string;
  value: string;
  times: string[];
  error?: boolean | string;
  /** The id of a message that stands elsewhere. */
  describedBy?: string;
  onChange: (time: string) => void;
}) {
  return (
    <TextField
      select
      label={label}
      size="small"
      value={value}
      onChange={(event) => onChange(event.target.value)}
      error={Boolean(error)}
      helperText={typeof error === "string" ? error : undefined}
      slotProps={{
        select: { native: true },
        inputLabel: { shrink: true },
        htmlInput: describedBy ? { "aria-describedby": describedBy } : undefined,
      }}
    >
      <option value="">–</option>
      {times.map((time) => (
        <option key={time} value={time}>
          {time === "24:00" ? "24:00 (midnight)" : time}
        </option>
      ))}
    </TextField>
  );
}
