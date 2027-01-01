import ChevronLeftIcon from "@mui/icons-material/ChevronLeft";
import ChevronRightIcon from "@mui/icons-material/ChevronRight";
import Box from "@mui/material/Box";
import IconButton from "@mui/material/IconButton";
import Typography from "@mui/material/Typography";
import { type CSSProperties, useId, useState } from "react";

import { dayLabels, days } from "@/features/food/labels";

import { entryKindLabels } from "./labels";
import {
  addDays,
  type DayPlan,
  describeSpans,
  formatDate,
  limits,
  planOf,
  weekdayOf,
} from "./rules";
import type { PanditSchedule } from "./types";

const hidden: CSSProperties = {
  position: "absolute",
  width: 1,
  height: 1,
  overflow: "hidden",
  clipPath: "inset(50%)",
  whiteSpace: "nowrap",
};

/** Each mark is a word and a colour, so that the colour alone never carries the meaning. */
const marks = {
  off: { text: "Off", meaning: "Whole day off", color: "error.main" },
  part: { text: "Less", meaning: "Part of the day unavailable", color: "warning.dark" },
  special: { text: "Extra", meaning: "Special working hours", color: "success.main" },
  regular: { text: "Work", meaning: "Weekly hours", color: "text.secondary" },
} as const;

function marksOf(plan: DayPlan): (keyof typeof marks)[] {
  if (plan.off) return ["off"];
  const changes = [
    ...(plan.unavailable.length > 0 ? (["part"] as const) : []),
    ...(plan.special.length > 0 ? (["special"] as const) : []),
  ];
  return changes.length > 0 ? changes : plan.regular.length > 0 ? ["regular"] : [];
}

const describe = (plan: DayPlan) =>
  [
    plan.off ? entryKindLabels[plan.off] : describeSpans(plan.working),
    ...(!plan.off && plan.unavailable.length > 0
      ? [`unavailable ${describeSpans(plan.unavailable)}`]
      : []),
    ...(!plan.off && plan.special.length > 0
      ? [`special hours ${describeSpans(plan.special)}`]
      : []),
  ].join("; ");

const monthOf = (date: string) => `${date.slice(0, 7)}-01`;
const nextMonth = (month: string) => monthOf(addDays(month, 31));
const monthFormat = new Intl.DateTimeFormat(undefined, {
  month: "long",
  year: "numeric",
  timeZone: "UTC",
});

/** One month with everything that applies on each day. For looking only; changes are made in the list below it. */
export function MonthCalendar({ schedule, today }: { schedule: PanditSchedule; today: string }) {
  const id = useId();
  const [month, setMonth] = useState(() => monthOf(today));
  const first = addDays(month, -days.indexOf(weekdayOf(month)));
  const end = nextMonth(month);
  const weeks = [];
  for (let monday = first; monday < end; monday = addDays(monday, 7))
    weeks.push(days.map((_, index) => addDays(monday, index)));
  const title = monthFormat.format(Date.parse(`${month}T00:00:00Z`));
  return (
    <Box sx={{ mb: 2 }}>
      <Box sx={{ display: "flex", alignItems: "center", gap: 1, mb: 1 }}>
        <IconButton
          aria-label="Previous month"
          disabled={month <= today}
          onClick={() => setMonth(monthOf(addDays(month, -1)))}
        >
          <ChevronLeftIcon />
        </IconButton>
        <Typography id={id} aria-live="polite" sx={{ fontWeight: 600, minWidth: 140 }}>
          {title}
        </Typography>
        <IconButton
          aria-label="Next month"
          disabled={end > addDays(today, limits.daysAhead)}
          onClick={() => setMonth(end)}
        >
          <ChevronRightIcon />
        </IconButton>
      </Box>
      <Box
        component="table"
        aria-labelledby={id}
        sx={{
          width: "100%",
          maxWidth: 720,
          tableLayout: "fixed",
          borderCollapse: "collapse",
          "& th, & td": { border: 1, borderColor: "divider", p: 0.5, textAlign: "center" },
          "& td": { height: 56, verticalAlign: "top" },
        }}
      >
        <thead>
          <tr>
            {days.map((day) => (
              <th key={day} scope="col" abbr={dayLabels[day]}>
                <Typography component="span" variant="body2">
                  {dayLabels[day].slice(0, 2)}
                </Typography>
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {weeks.map((week) => (
            <tr key={week[0]}>
              {week.map((date) =>
                date < month || date >= end ? (
                  <td key={date} />
                ) : date < today ? (
                  <Box component="td" key={date} sx={{ color: "text.disabled" }}>
                    <time dateTime={date}>{Number(date.slice(8))}</time>
                  </Box>
                ) : (
                  <Day
                    key={date}
                    date={date}
                    isToday={date === today}
                    plan={planOf(schedule, date)}
                  />
                ),
              )}
            </tr>
          ))}
        </tbody>
      </Box>
      <Box
        component="ul"
        aria-label="What the marks mean"
        sx={{ m: 0, mt: 1, p: 0, listStyle: "none", display: "flex", flexWrap: "wrap", gap: 2 }}
      >
        {Object.values(marks).map(({ text, meaning, color }) => (
          <Typography component="li" variant="body2" key={text}>
            <Box component="span" sx={{ color, fontWeight: 600 }}>
              {text}
            </Box>{" "}
            {meaning}
          </Typography>
        ))}
      </Box>
    </Box>
  );
}

function Day({ date, isToday, plan }: { date: string; isToday: boolean; plan: DayPlan }) {
  const text = describe(plan);
  return (
    <td title={`${formatDate(date)}: ${text}`} aria-current={isToday ? "date" : undefined}>
      <Box
        component="time"
        dateTime={date}
        sx={isToday ? { fontWeight: 700, textDecoration: "underline" } : undefined}
      >
        {Number(date.slice(8))}
      </Box>
      <span style={hidden}>{text}</span>
      {marksOf(plan).map((mark) => (
        <Box
          key={mark}
          aria-hidden
          sx={{ color: marks[mark].color, fontSize: 11, fontWeight: 600, lineHeight: 1.3 }}
        >
          {marks[mark].text}
        </Box>
      ))}
    </td>
  );
}
