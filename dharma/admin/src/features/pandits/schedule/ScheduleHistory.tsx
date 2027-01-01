import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Dialog from "@mui/material/Dialog";
import DialogActions from "@mui/material/DialogActions";
import DialogContent from "@mui/material/DialogContent";
import DialogTitle from "@mui/material/DialogTitle";
import Stack from "@mui/material/Stack";
import TablePagination from "@mui/material/TablePagination";
import Typography from "@mui/material/Typography";
import { useId, useState } from "react";

import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";
import { AccountName } from "@/features/food/admin/AccountName";
import { labelOf } from "@/features/food/labels";
import { Facts, Section } from "@/features/food/Section";
import { formatDateTime } from "@/features/shops/format";

import { useScheduleChange, useScheduleHistory } from "./hooks";
import { actionLabels, changedByLabels } from "./labels";
import { type ListItem, LongList } from "./LongList";
import { describeSummary, stateBefore } from "./rules";
import type { ScheduleChange, ScheduleChangeDetails } from "./types";

const pageSize = 10;

/** Every change, the latest first. For administrators only, and nothing in it can be changed. */
export function ScheduleHistorySection({ panditId }: { panditId: string }) {
  const history = useScheduleHistory(panditId);
  const [page, setPage] = useState(0);
  const [open, setOpen] = useState<ScheduleChange | null>(null);
  const changes = history.data ?? [];
  const first = page * pageSize;
  return (
    <Section title="Schedule history">
      {history.isPending ? (
        <TableSkeleton label="Loading the schedule history" rows={3} />
      ) : history.isError ? (
        <ErrorState error={history.error} onRetry={() => void history.refetch()} />
      ) : changes.length === 0 ? (
        <EmptyState title="No changes yet" />
      ) : (
        <>
          <Box component="ol" aria-label="Changes" sx={{ m: 0, p: 0, listStyle: "none" }}>
            {changes.slice(first, first + pageSize).map((change, index) => (
              <Box
                component="li"
                key={change.scheduleVersion}
                sx={{ py: 1.5, borderTop: 1, borderColor: "divider" }}
              >
                <Change
                  change={change}
                  before={stateBefore(changes, first + index)}
                  onOpen={() => setOpen(change)}
                />
              </Box>
            ))}
          </Box>
          {changes.length > pageSize ? (
            <TablePagination
              component="div"
              count={changes.length}
              page={page}
              rowsPerPage={pageSize}
              rowsPerPageOptions={[pageSize]}
              onPageChange={(_, next) => setPage(next)}
            />
          ) : null}
        </>
      )}
      {open ? (
        <FullListsDialog panditId={panditId} change={open} onClose={() => setOpen(null)} />
      ) : null}
    </Section>
  );
}

function Change({
  change,
  before,
  onOpen,
}: {
  change: ScheduleChange;
  before: string | null;
  onOpen: () => void;
}) {
  const { action, by, byUserId, atUtc, summary } = change;
  const hasLists = action === "service_area_changed" || action === "poojas_changed";
  const text = describeSummary(action, summary);
  return (
    <>
      <Typography sx={{ fontWeight: 600 }}>{labelOf(actionLabels, action)}</Typography>
      <Facts
        items={[
          ["When", formatDateTime(atUtc)],
          [`By (${labelOf(changedByLabels, by)})`, <AccountName key="by" userId={byUserId} />],
          ...(before === null
            ? ([[hasLists ? "Summary" : "What", text]] as [string, string][])
            : ([
                ["Before", before],
                ["After", text],
              ] as [string, string][])),
        ]}
      />
      {hasLists ? (
        <>
          {/ and \d+ more(?:;|$)/.test(summary) ? (
            <Typography variant="body2" color="text.secondary">
              This summary is shortened. Open the full lists to see everything.
            </Typography>
          ) : null}
          <Button
            size="small"
            aria-label={`Show the full lists of ${labelOf(actionLabels, action)}, ${formatDateTime(atUtc)}`}
            onClick={onOpen}
          >
            Show the full lists
          </Button>
        </>
      ) : null}
    </>
  );
}

const listsOf = ({
  serviceArea,
  poojas,
}: ScheduleChangeDetails): { one: string; before: ListItem[]; after: ListItem[] } | null => {
  const codes = (values: string[]) => values.map((code) => ({ key: code, text: code }));
  const names = (values: { poojaId: string; name: string }[]) =>
    values.map(({ poojaId, name }) => ({ key: poojaId, text: name }));
  if (serviceArea)
    return {
      one: "PIN code",
      before: codes(serviceArea.before),
      after: codes(serviceArea.after),
    };
  return poojas ? { one: "Pooja", before: names(poojas.before), after: names(poojas.after) } : null;
};

function FullListsDialog({
  panditId,
  change,
  onClose,
}: {
  panditId: string;
  change: ScheduleChange;
  onClose: () => void;
}) {
  const titleId = useId();
  const details = useScheduleChange(panditId, change.scheduleVersion);
  const lists = details.data ? listsOf(details.data) : null;
  const without = (items: ListItem[], others: ListItem[]) =>
    items.filter(({ key }) => !others.some((other) => other.key === key));
  return (
    <Dialog open onClose={onClose} aria-labelledby={titleId} fullWidth maxWidth="md">
      <DialogTitle id={titleId}>
        {labelOf(actionLabels, change.action)}, {formatDateTime(change.atUtc)}
      </DialogTitle>
      <DialogContent>
        {details.isPending ? (
          <TableSkeleton label="Loading the full lists" rows={3} />
        ) : details.isError ? (
          <ErrorState error={details.error} onRetry={() => void details.refetch()} />
        ) : lists ? (
          <Stack spacing={3}>
            {(
              [
                ["Added", without(lists.after, lists.before), "Nothing was added."],
                ["Removed", without(lists.before, lists.after), "Nothing was removed."],
                ["Whole list before", lists.before, "The list before was empty."],
                ["Whole list after", lists.after, "The list after was empty."],
              ] as const
            ).map(([label, items, empty]) => (
              <LongList key={label} label={label} one={lists.one} items={items} empty={empty} />
            ))}
          </Stack>
        ) : (
          <Alert severity="warning">
            The full lists of this change are not recorded. Only the summary is available.
          </Alert>
        )}
      </DialogContent>
      <DialogActions sx={{ px: 3, pb: 2 }}>
        <Button onClick={onClose}>Close</Button>
      </DialogActions>
    </Dialog>
  );
}
