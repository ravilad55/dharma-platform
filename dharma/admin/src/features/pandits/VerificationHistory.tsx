import Box from "@mui/material/Box";
import Typography from "@mui/material/Typography";

import { ErrorState, TableSkeleton } from "@/components/StateViews";
import { AccountName } from "@/features/food/admin/AccountName";
import { labelOf } from "@/features/food/labels";
import { Facts, Section } from "@/features/food/Section";
import { formatDateTime } from "@/features/shops/format";

import { usePanditVerifications } from "./hooks";
import { checkLabels, stepReasonLabels, verificationStatusLabels } from "./labels";
import type { VerificationStep } from "./types";

/** Every decision, the latest first. Nothing here can be changed. */
export function VerificationHistory({ panditId }: { panditId: string }) {
  const history = usePanditVerifications(panditId);
  return (
    <Section title="Verification history">
      {history.isPending ? (
        <TableSkeleton label="Loading the history" rows={3} />
      ) : history.isError ? (
        <ErrorState error={history.error} onRetry={() => void history.refetch()} />
      ) : (
        <Box component="ol" reversed sx={{ m: 0, pl: 3 }}>
          {history.data.toReversed().map((step) => (
            <Box component="li" key={step.number} value={step.number} sx={{ mb: 2 }}>
              <Step step={step} />
            </Box>
          ))}
        </Box>
      )}
    </Section>
  );
}

function Step({ step }: { step: VerificationStep }) {
  return (
    <>
      <Typography sx={{ fontWeight: 600 }}>
        {step.fromStatus === null
          ? "Submitted"
          : step.toStatus === "pending"
            ? "Reopened"
            : labelOf(verificationStatusLabels, step.toStatus)}
      </Typography>
      <Facts
        items={[
          ["When", formatDateTime(step.atUtc)],
          ["Administrator", <AccountName key="by" userId={step.decidedByUserId} />],
          ...(step.reason
            ? ([["Reason", labelOf(stepReasonLabels, step.reason)]] as [string, string][])
            : []),
          ...(step.checks.length > 0
            ? ([
                [
                  "Checks",
                  step.checks
                    .map(
                      ({ check, passed }) =>
                        `${labelOf(checkLabels, check)}: ${passed ? "passed" : "not passed"}`,
                    )
                    .join("\n"),
                ],
              ] as [string, string][])
            : []),
          ...(step.note ? ([["Internal note", step.note]] as [string, string][]) : []),
        ]}
      />
    </>
  );
}
