import DeleteOutlineIcon from "@mui/icons-material/DeleteOutlined";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import FormHelperText from "@mui/material/FormHelperText";
import IconButton from "@mui/material/IconButton";
import Typography from "@mui/material/Typography";
import { useId, useState } from "react";

import { bringIntoView } from "@/features/food/bringIntoView";
import type { CloseDialog } from "@/features/food/ChangeDialog";
import { dayLabels, days } from "@/features/food/labels";
import { Facts, Section } from "@/features/food/Section";

import { usePanditChange } from "../hooks";
import { scheduleApi, type ScheduleSide } from "./api";
import { type DraftPeriod, endTimes, limits, problemsOfWeek, startTimes } from "./rules";
import { ScheduleDialog } from "./ScheduleDialog";
import { TimeSelect } from "./TimeSelect";
import type { PanditSchedule, Weekday } from "./types";

export function WeeklyHoursSection({
  schedule,
  onEdit,
}: {
  schedule: PanditSchedule;
  onEdit: () => void;
}) {
  const { periods, timeZone } = schedule;
  return (
    <Section
      title="Weekly hours"
      actions={
        <Button size="small" variant="outlined" onClick={onEdit}>
          Edit weekly hours
        </Button>
      }
    >
      <Typography variant="body2" color="text.secondary" sx={{ mb: 1 }}>
        The normal week, in the time zone {timeZone}.
      </Typography>
      {periods.length === 0 ? (
        <Alert severity="info" role="note" sx={{ mb: 1 }}>
          No working hours yet, so there are no free times.
        </Alert>
      ) : null}
      <Facts
        items={days.map((day) => [
          dayLabels[day],
          periods
            .filter((period) => period.day === day)
            .map(({ from, until }) => `${from}–${until}`)
            .join("\n") || "Not working",
        ])}
      />
    </Section>
  );
}

const draftOf = (day: Weekday, from = "", until = ""): DraftPeriod => ({
  key: crypto.randomUUID(),
  day,
  from,
  until,
});

/** Always the whole week, as it was when the dialog opened. */
export function WeeklyHoursDialog({
  side,
  schedule,
  onClose,
}: {
  side: ScheduleSide;
  schedule: PanditSchedule;
  onClose: CloseDialog;
}) {
  const id = useId();
  const change = usePanditChange((periods: DraftPeriod[]) =>
    scheduleApi.setHours(
      side,
      schedule,
      periods.map(({ day, from, until }) => ({ day, from, until })),
    ),
  );
  const [periods, setPeriods] = useState(() =>
    schedule.periods.map(({ day, from, until }) => draftOf(day, from, until)),
  );
  const [submitted, setSubmitted] = useState(false);
  const problems = submitted ? problemsOfWeek(periods) : new Map<string, string>();

  const set = (key: string, part: Partial<DraftPeriod>) =>
    setPeriods(periods.map((period) => (period.key === key ? { ...period, ...part } : period)));
  const copy = (source: Weekday) => {
    const ofDay = periods.filter(({ day }) => day === source);
    setPeriods(
      days.flatMap((day) =>
        day === source ? ofDay : ofDay.map(({ from, until }) => draftOf(day, from, until)),
      ),
    );
  };

  return (
    <ScheduleDialog
      title="Weekly hours"
      submitLabel="Save weekly hours"
      change={change}
      onSubmit={(event) => {
        event.preventDefault();
        setSubmitted(true);
        if (problemsOfWeek(periods).size > 0) return;
        change.mutate(periods, { onSuccess: () => onClose("The weekly hours were saved.") });
      }}
      onClose={onClose}
    >
      {problems.size > 0 ? (
        <Alert ref={bringIntoView} severity="error">
          Nothing was sent. Correct the marked periods first.
        </Alert>
      ) : null}
      <Typography variant="body2" color="text.secondary">
        Times are in the time zone {schedule.timeZone}. A break is the gap between two periods. For
        work past midnight, end at 24:00 and start the next day at 00:00.
      </Typography>
      {days.map((day) => {
        const ofDay = periods.filter((period) => period.day === day);
        const name = dayLabels[day];
        return (
          <Box key={day} role="group" aria-labelledby={`${id}-${day}`}>
            <Typography id={`${id}-${day}`} sx={{ fontWeight: 600, mb: 1 }}>
              {name}
              {ofDay.length === 0 ? (
                <Typography component="span" color="text.secondary">
                  {" "}
                  · Not working
                </Typography>
              ) : null}
            </Typography>
            {ofDay.map(({ key, from, until }, index) => {
              const which = `${name}, period ${index + 1}`;
              const problem = problems.get(key);
              return (
                <Box key={key} role="group" aria-label={which} sx={{ mb: 1 }}>
                  <Box sx={{ display: "flex", gap: 1, alignItems: "center" }}>
                    <TimeSelect
                      label="From"
                      value={from}
                      times={startTimes}
                      error={problem !== undefined}
                      describedBy={problem ? `${id}-${key}` : undefined}
                      onChange={(time) => set(key, { from: time })}
                    />
                    <TimeSelect
                      label="Until"
                      value={until}
                      times={endTimes}
                      error={problem !== undefined}
                      describedBy={problem ? `${id}-${key}` : undefined}
                      onChange={(time) => set(key, { until: time })}
                    />
                    <IconButton
                      aria-label={`Remove ${which}`}
                      onClick={() => setPeriods(periods.filter((period) => period.key !== key))}
                    >
                      <DeleteOutlineIcon />
                    </IconButton>
                  </Box>
                  {problem ? (
                    <FormHelperText id={`${id}-${key}`} error>
                      {problem}
                    </FormHelperText>
                  ) : null}
                </Box>
              );
            })}
            <Box sx={{ display: "flex", flexWrap: "wrap", gap: 1 }}>
              <Button
                size="small"
                aria-label={`Add a period on ${name}`}
                disabled={ofDay.length >= limits.periodsPerDay}
                onClick={() => setPeriods([...periods, draftOf(day)])}
              >
                Add a period
              </Button>
              {ofDay.length > 0 ? (
                <Button
                  size="small"
                  aria-label={`Use the hours of ${name} on every day`}
                  onClick={() => copy(day)}
                >
                  Use on every day
                </Button>
              ) : null}
            </Box>
            {ofDay.length >= limits.periodsPerDay ? (
              <FormHelperText>A day has at most {limits.periodsPerDay} periods.</FormHelperText>
            ) : null}
          </Box>
        );
      })}
    </ScheduleDialog>
  );
}
