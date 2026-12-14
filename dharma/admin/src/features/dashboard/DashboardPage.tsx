import Grid from "@mui/material/Grid";

import { InfoNotice } from "@/components/InfoNotice";
import { PageHeader } from "@/components/PageHeader";
import { StatCard } from "@/components/StatCard";
import { useAuth } from "@/features/auth/authContext";
import { hasAnyRole } from "@/features/auth/roles";

import { dashboardMetrics } from "./metrics";

export function DashboardPage() {
  const { user, roles } = useAuth();
  const metrics = dashboardMetrics.filter((metric) => hasAnyRole(roles, metric.roles));
  const greeting = user?.displayName ? `Welcome, ${user.displayName}` : "Welcome";

  return (
    <>
      <PageHeader title="Dashboard" description={greeting} />
      <InfoNotice>
        Platform statistics are not available yet. The Dharma API does not provide admin summary
        data, so no figures are shown rather than estimates.
      </InfoNotice>
      <Grid container spacing={2}>
        {metrics.map((metric) => (
          <Grid key={metric.key} size={{ xs: 12, sm: 6, lg: 4, xl: 3 }}>
            <StatCard
              label={metric.label}
              icon={metric.icon}
              value={null}
              caption={metric.unavailableReason}
            />
          </Grid>
        ))}
      </Grid>
    </>
  );
}
