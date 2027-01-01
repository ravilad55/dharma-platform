import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Chip from "@mui/material/Chip";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { useState } from "react";

import { ErrorState, TableSkeleton } from "@/components/StateViews";
import { labelOf } from "@/features/food/labels";
import { Facts, Section } from "@/features/food/Section";

import { useScheduleCheck } from "./hooks";
import { checkReasonLabels, entryKindLabels } from "./labels";
import { type FoundPooja, PoojaSearch } from "./PoojaSearch";
import {
  clockOf,
  counted,
  describeDuration,
  describeSpans,
  formatDate,
  isDate,
  isPostalCode,
  planOf,
} from "./rules";
import type { CheckQuery, PanditSchedule } from "./types";

/** For administrators: what the server's own calculation says about this Pandit. It reserves nothing. */
export function AvailabilityCheckSection({ schedule }: { schedule: PanditSchedule }) {
  const [pooja, setPooja] = useState<FoundPooja | null>(null);
  const [postalCode, setPostalCode] = useState("");
  const [date, setDate] = useState("");
  const [submitted, setSubmitted] = useState(false);
  const [asked, setAsked] = useState<{ query: CheckQuery; name: string } | null>(null);
  const code = postalCode.trim();
  const problems = {
    pooja: pooja ? undefined : "Choose a Pooja.",
    postalCode: isPostalCode(code)
      ? undefined
      : "A PIN code has six digits and does not start with 0.",
    date: isDate(date) ? undefined : "Choose a day.",
  };
  const shown: Partial<typeof problems> = submitted ? problems : {};
  return (
    <Section title="Check free times">
      <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
        An internal check of this Pandit for one Pooja, one PIN code and one day. It books and holds
        nothing, and customers do not see it.
      </Typography>
      <Box
        component="form"
        noValidate
        aria-label="Check free times"
        onSubmit={(event: React.FormEvent) => {
          event.preventDefault();
          setSubmitted(true);
          if (!pooja || problems.postalCode || problems.date) return;
          setAsked({
            query: { poojaId: pooja.poojaId, postalCode: code, date },
            name: pooja.name,
          });
        }}
        sx={{ display: "flex", flexWrap: "wrap", gap: 2, alignItems: "flex-start", mb: 2 }}
      >
        <Box sx={{ flex: "2 1 260px" }}>
          <PoojaSearch
            label="Pooja"
            value={pooja}
            onChange={setPooja}
            onlyPublished={false}
            error={shown.pooja}
          />
        </Box>
        <Box sx={{ flex: "1 1 140px" }}>
          <TextField
            label="PIN code"
            value={postalCode}
            onChange={(event) => setPostalCode(event.target.value)}
            error={Boolean(shown.postalCode)}
            helperText={shown.postalCode}
            slotProps={{ htmlInput: { inputMode: "numeric", autoComplete: "off", maxLength: 10 } }}
          />
        </Box>
        <Box sx={{ flex: "1 1 160px" }}>
          <TextField
            label="Day"
            type="date"
            value={date}
            onChange={(event) => setDate(event.target.value)}
            error={Boolean(shown.date)}
            helperText={shown.date}
            slotProps={{ inputLabel: { shrink: true } }}
          />
        </Box>
        <Button type="submit" variant="outlined">
          Check
        </Button>
      </Box>
      {asked ? <Answer schedule={schedule} {...asked} /> : null}
    </Section>
  );
}

function Answer({
  schedule,
  query,
  name,
}: {
  schedule: PanditSchedule;
  query: CheckQuery;
  name: string;
}) {
  const check = useScheduleCheck(schedule.panditId, query);
  if (check.isPending) return <TableSkeleton label="Calculating the free times" rows={2} />;
  if (check.isError) return <ErrorState error={check.error} onRetry={() => void check.refetch()} />;
  const { times, missing, durationMinutes, requiredPandits } = check.data;
  const plan = planOf(schedule, query.date);
  return (
    <Box role="region" aria-label="Result">
      <Typography variant="h3" sx={{ mb: 1 }}>
        {name}, {query.postalCode}, {formatDate(query.date)}
      </Typography>
      {missing.length > 0 ? (
        <Alert severity="warning" role="status" sx={{ mb: 1 }}>
          No free times, because:
          <Box component="ul" sx={{ m: 0, pl: 3 }}>
            {missing.map((reason) => (
              <li key={reason}>{labelOf(checkReasonLabels, reason)}</li>
            ))}
          </Box>
        </Alert>
      ) : (
        <>
          <Typography role="status" sx={{ mb: 1 }}>
            {counted(times.length, "possible start")} on the clock at the place of the ceremony:
          </Typography>
          <Box
            component="ul"
            aria-label="Free times"
            sx={{ m: 0, mb: 2, p: 0, listStyle: "none", display: "flex", flexWrap: "wrap", gap: 1 }}
          >
            {times.map(({ startsAt, endsAt }) => (
              <li key={startsAt}>
                <Chip
                  variant="outlined"
                  color="success"
                  label={`${clockOf(startsAt)}–${clockOf(endsAt)}${
                    startsAt.slice(0, 10) === endsAt.slice(0, 10) ? "" : " (next day)"
                  }`}
                />
              </li>
            ))}
          </Box>
        </>
      )}
      <Facts
        items={[
          [
            "Duration of the Pooja",
            durationMinutes === null ? "Not published yet" : describeDuration(durationMinutes),
          ],
          [
            "Pandits needed",
            requiredPandits === null
              ? "Not published yet"
              : requiredPandits > 1
                ? `${requiredPandits}. Customers see a time only if enough Pandits are free.`
                : requiredPandits,
          ],
          ["Weekly hours on this day", describeSpans(plan.regular, "None")],
          ["Special hours", describeSpans(plan.special, "None")],
          [
            "Unavailable",
            plan.off
              ? `Whole day (${labelOf(entryKindLabels, plan.off)})`
              : describeSpans(plan.unavailable, "Nothing"),
          ],
          ["Working time that is left", describeSpans(plan.working)],
          ["Travel pause", describeDuration(schedule.travelBufferMinutes)],
          ["Time zone of the schedule", schedule.timeZone],
        ]}
      />
    </Box>
  );
}
