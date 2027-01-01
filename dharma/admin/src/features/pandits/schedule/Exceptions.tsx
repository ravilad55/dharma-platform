import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Chip, { type ChipProps } from "@mui/material/Chip";
import FormControl from "@mui/material/FormControl";
import FormControlLabel from "@mui/material/FormControlLabel";
import FormLabel from "@mui/material/FormLabel";
import Radio from "@mui/material/Radio";
import RadioGroup from "@mui/material/RadioGroup";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { useId, useState } from "react";

import type { CloseDialog } from "@/features/food/ChangeDialog";
import { labelOf, options } from "@/features/food/labels";
import { Section } from "@/features/food/Section";

import { usePanditChange } from "../hooks";
import { scheduleApi, type ScheduleSide } from "./api";
import { entryKindLabels, entryKindMeanings } from "./labels";
import { MonthCalendar } from "./MonthCalendar";
import {
  addDays,
  counted,
  describeEntry,
  describeSpans,
  endTimes,
  formatDate,
  hasTimes,
  limits,
  planOf,
  problemsOfEntry,
  startTimes,
  todayIn,
  usageOf,
} from "./rules";
import { ScheduleDialog } from "./ScheduleDialog";
import { TimeSelect } from "./TimeSelect";
import type { CalendarEntry, CalendarEntryInput, EntryKind, PanditSchedule } from "./types";

const kindColors: Record<EntryKind, ChipProps["color"]> = {
  day_off: "error",
  holiday: "error",
  unavailable: "warning",
  special_hours: "success",
};

export function ExceptionsSection({
  schedule,
  onAdd,
  onRemove,
}: {
  schedule: PanditSchedule;
  onAdd: () => void;
  onRemove: (entry: CalendarEntry) => void;
}) {
  const { entries, timeZone } = schedule;
  return (
    <Section
      title="Calendar and exceptions"
      actions={
        <Button size="small" variant="outlined" onClick={onAdd}>
          Add an exception
        </Button>
      }
    >
      <Typography variant="body2" color="text.secondary" sx={{ mb: 1 }}>
        Dates and times are in the time zone {timeZone}. Time off always wins over working hours.
      </Typography>
      <MonthCalendar schedule={schedule} today={todayIn(timeZone)} />
      <Typography variant="h3" sx={{ mb: 0.5 }}>
        Exceptions from today on
      </Typography>
      <Typography variant="body2" color="text.secondary" sx={{ mb: 1 }}>
        {usageOf(schedule)}.
      </Typography>
      {entries.length === 0 ? (
        <Typography color="text.secondary">
          No exceptions. The weekly hours apply on every day.
        </Typography>
      ) : (
        <Box component="ul" aria-label="Exceptions" sx={{ m: 0, p: 0, listStyle: "none" }}>
          {entries.map((entry) => (
            <Box
              component="li"
              key={entry.id}
              sx={{
                display: "flex",
                flexWrap: "wrap",
                gap: 1,
                alignItems: "center",
                py: 1,
                borderTop: 1,
                borderColor: "divider",
              }}
            >
              <Chip
                size="small"
                variant="outlined"
                color={kindColors[entry.kind]}
                label={labelOf(entryKindLabels, entry.kind)}
              />
              <Typography sx={{ flex: "1 1 180px" }}>{describeEntry(entry)}</Typography>
              <Button
                size="small"
                color="error"
                aria-label={`Remove: ${labelOf(entryKindLabels, entry.kind)}, ${describeEntry(entry)}`}
                onClick={() => onRemove(entry)}
              >
                Remove
              </Button>
            </Box>
          ))}
        </Box>
      )}
    </Section>
  );
}

/** What the exception would do, before it is saved. */
function effectOf(schedule: PanditSchedule, entry: CalendarEntryInput): string {
  const after = { ...schedule, entries: [...schedule.entries, entry] };
  if (hasTimes(entry.kind)) {
    const [now, then] = [planOf(schedule, entry.firstDate), planOf(after, entry.firstDate)].map(
      ({ working }) => describeSpans(working),
    );
    return now === then
      ? `This changes nothing on ${formatDate(entry.firstDate)}. Working hours stay: ${now}.`
      : `Working hours on ${formatDate(entry.firstDate)}: ${then}. Without this exception: ${now}.`;
  }
  let [total, working] = [0, 0];
  for (let date = entry.firstDate; date <= entry.lastDate; date = addDays(date, 1)) {
    total++;
    if (planOf(schedule, date).working.length > 0) working++;
  }
  return `${counted(total, "whole day")} without work. Working hours are taken away on ${counted(working, "day")}.`;
}

export function AddEntryDialog({
  side,
  schedule,
  onClose,
}: {
  side: ScheduleSide;
  schedule: PanditSchedule;
  onClose: CloseDialog;
}) {
  const id = useId();
  const change = usePanditChange((entry: CalendarEntryInput) =>
    scheduleApi.addEntry(side, schedule, entry),
  );
  const [kind, setKind] = useState<EntryKind>("day_off");
  const [firstDate, setFirstDate] = useState("");
  const [lastDate, setLastDate] = useState("");
  const [from, setFrom] = useState("");
  const [until, setUntil] = useState("");
  const [submitted, setSubmitted] = useState(false);
  const today = todayIn(schedule.timeZone);
  const partial = hasTimes(kind);
  const entry: CalendarEntryInput = partial
    ? { kind, firstDate, lastDate: firstDate, from, until }
    : { kind, firstDate, lastDate: lastDate || firstDate, from: null, until: null };
  const found = problemsOfEntry(entry, today);
  const isComplete = Object.keys(found).length === 0;
  const problems = submitted ? found : {};
  const dates = {
    type: "date",
    slotProps: {
      inputLabel: { shrink: true },
      htmlInput: { min: today, max: addDays(today, limits.daysAhead) },
    },
  };
  return (
    <ScheduleDialog
      title="Add an exception"
      submitLabel="Add exception"
      change={change}
      onSubmit={(event) => {
        event.preventDefault();
        setSubmitted(true);
        if (isComplete)
          change.mutate(entry, { onSuccess: () => onClose("The exception was added.") });
      }}
      onClose={onClose}
    >
      <FormControl>
        <FormLabel id={id}>What is it?</FormLabel>
        <RadioGroup
          aria-labelledby={id}
          value={kind}
          onChange={(_, next) => setKind(next as EntryKind)}
        >
          {options(entryKindLabels).map(({ value, label }) => (
            <FormControlLabel
              key={value}
              value={value}
              control={<Radio />}
              label={
                <>
                  {label}
                  <Typography variant="body2" color="text.secondary">
                    {entryKindMeanings[value]}
                  </Typography>
                </>
              }
            />
          ))}
        </RadioGroup>
      </FormControl>
      <TextField
        label={partial ? "Day" : "First day"}
        required
        value={firstDate}
        onChange={(event) => setFirstDate(event.target.value)}
        error={Boolean(problems.firstDate)}
        helperText={problems.firstDate}
        {...dates}
      />
      {partial ? (
        <Box sx={{ display: "flex", gap: 1 }}>
          <TimeSelect
            label="From"
            value={from}
            times={startTimes}
            error={problems.from}
            onChange={setFrom}
          />
          <TimeSelect
            label="Until"
            value={until}
            times={endTimes}
            error={problems.until}
            onChange={setUntil}
          />
        </Box>
      ) : (
        <TextField
          label="Last day"
          value={lastDate}
          onChange={(event) => setLastDate(event.target.value)}
          error={Boolean(problems.lastDate)}
          helperText={problems.lastDate ?? "Leave it empty for a single day."}
          {...dates}
        />
      )}
      <Box role="status">
        {isComplete ? (
          <Alert severity="info" role="note">
            {effectOf(schedule, entry)}
          </Alert>
        ) : null}
      </Box>
      <Typography variant="body2" color="text.secondary">
        Dates and times are in the time zone {schedule.timeZone}. No reason is asked for, and none
        is stored.
      </Typography>
    </ScheduleDialog>
  );
}

export function RemoveEntryDialog({
  side,
  schedule,
  entry,
  onClose,
}: {
  side: ScheduleSide;
  schedule: PanditSchedule;
  entry: CalendarEntry;
  onClose: CloseDialog;
}) {
  const change = usePanditChange(() => scheduleApi.cancelEntry(side, schedule, entry));
  return (
    <ScheduleDialog
      title="Remove this exception?"
      submitLabel="Remove exception"
      tone="danger"
      change={change}
      onSubmit={(event) => {
        event.preventDefault();
        change.mutate(undefined, { onSuccess: () => onClose("The exception was removed.") });
      }}
      onClose={onClose}
    >
      <Typography>
        {labelOf(entryKindLabels, entry.kind)}, {describeEntry(entry)}
      </Typography>
      <Typography>
        {entry.kind === "special_hours"
          ? "These extra working hours are taken away."
          : "The working hours of this time apply again."}{" "}
        The history keeps the exception.
      </Typography>
    </ScheduleDialog>
  );
}
