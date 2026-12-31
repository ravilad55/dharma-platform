import Alert from "@mui/material/Alert";
import Typography from "@mui/material/Typography";

import { PageHeader } from "@/components/PageHeader";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";
import { Facts, Section } from "@/features/food/Section";

import { useOwnPandits } from "./hooks";
import { verificationMeaning } from "./labels";
import { ProviderStatusChip, VerificationStatusChip } from "./PanditChips";
import type { MissingRequirement, OwnPandit } from "./types";

/** In the order of the steps, as a Pandit understands them. */
const missingTexts: Record<MissingRequirement, string> = {
  not_verified: "Verification by Dharma",
  provider_inactive: "Activation by a Dharma administrator",
  no_active_member: "An active account",
};

const openStepsOf = (missing: MissingRequirement[]) =>
  (Object.keys(missingTexts) as MissingRequirement[])
    .filter((code) => missing.includes(code))
    .map((code) => missingTexts[code]);

function summaryOf({ missing, verificationStatus }: OwnPandit): {
  severity: "success" | "info" | "warning";
  text: string;
} {
  if (missing.length === 0)
    return { severity: "success", text: "Your profile is verified and active." };
  if (verificationStatus === "pending")
    return {
      severity: "info",
      text: "Your profile awaits verification. A Dharma administrator will contact you. There is nothing to do on this page.",
    };
  if (verificationStatus === "verified")
    return { severity: "info", text: "Your profile is verified, but it is not active at present." };
  return {
    severity: "warning",
    text: "Your profile is not verified at present. Contact Dharma support if you have questions.",
  };
}

/** The start page of a Pandit: the own profile and where it stands. Read only. */
export function MyPanditPage() {
  const own = useOwnPandits();
  return (
    <>
      <PageHeader title="My profile" description="Your Pandit profile at Dharma." />
      {own.isPending ? (
        <TableSkeleton label="Loading your profile" />
      ) : own.isError ? (
        <ErrorState error={own.error} onRetry={() => void own.refetch()} />
      ) : own.data.length === 0 ? (
        <EmptyState
          title="No profile is linked to your account"
          message="Contact Dharma support if you expected one."
        />
      ) : (
        own.data.map((pandit) => <OwnProfile key={pandit.id} pandit={pandit} />)
      )}
    </>
  );
}

function OwnProfile({ pandit }: { pandit: OwnPandit }) {
  const { profile, missing } = pandit;
  const { severity, text } = summaryOf(pandit);
  return (
    <>
      <Alert severity={severity} role="note" sx={{ mb: 2 }}>
        {text}
      </Alert>
      <Section title="Status">
        <Facts
          items={[
            ["Status", <ProviderStatusChip key="status" status={pandit.providerStatus} />],
            [
              "Verification",
              <VerificationStatusChip key="verification" status={pandit.verificationStatus} />,
            ],
            ["Still missing", openStepsOf(missing).join("\n") || "Nothing"],
          ]}
        />
        <Typography variant="body2" color="text.secondary" sx={{ mt: 1 }}>
          Verification means: {verificationMeaning}
        </Typography>
      </Section>
      <Section title={profile.displayName}>
        <Facts
          items={[
            ["Description", profile.description],
            ["Years of experience", profile.experienceYears],
            ["City", profile.city],
            ["State", profile.state],
            ["Languages", profile.languages.join(", ")],
          ]}
        />
        <Typography variant="body2" color="text.secondary" sx={{ mt: 1 }}>
          To correct something, contact Dharma support.
        </Typography>
      </Section>
    </>
  );
}
