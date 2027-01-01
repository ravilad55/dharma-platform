import Alert from "@mui/material/Alert";
import Typography from "@mui/material/Typography";
import { useState } from "react";
import { useParams } from "react-router";

import { InfoNotice } from "@/components/InfoNotice";
import { PageBreadcrumbs } from "@/components/PageBreadcrumbs";
import { PageHeader } from "@/components/PageHeader";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";
import type { CloseDialog } from "@/features/food/ChangeDialog";
import { labelOf } from "@/features/food/labels";
import { isNotFound } from "@/features/food/rules";
import { useNotice } from "@/features/food/useNotice";

import { useOwnPandits, usePandit } from "../hooks";
import { missingLabels } from "../labels";
import { panditPath, panditsPath } from "../paths";
import type { AdminPandit, OwnPandit } from "../types";
import { AvailabilityCheckSection } from "./AvailabilityCheck";
import { AddEntryDialog, ExceptionsSection, RemoveEntryDialog } from "./Exceptions";
import { useSchedule } from "./hooks";
import { PerformedPoojasDialog, PerformedPoojasSection } from "./PerformedPoojas";
import { ScheduleHistorySection } from "./ScheduleHistory";
import { ServiceAreaDialog, ServiceAreaSection } from "./ServiceArea";
import { ScheduleOverview, SettingsDialog } from "./Settings";
import type { CalendarEntry, PanditSchedule } from "./types";
import { WeeklyHoursDialog, WeeklyHoursSection } from "./WeeklyHours";

/** The schedule as it was when the dialog opened: its version is the one that is sent. */
type OpenDialog = { schedule: PanditSchedule } & (
  | { action: "hours" | "add" | "settings" | "area" | "poojas" }
  | { action: "remove"; entry: CalendarEntry }
);

function useDialogs() {
  const [dialog, setDialog] = useState<OpenDialog | null>(null);
  const { notice, notify } = useNotice();
  const close: CloseDialog = (message) => {
    setDialog(null);
    notify(message);
  };
  return { dialog, open: setDialog, close, notice };
}

const outdated = (
  <Alert severity="warning" role="alert" sx={{ mb: 2 }}>
    The latest data could not be loaded. This may be out of date.
  </Alert>
);

/** Everything about the availability of one Pandit, for administrators. */
export function PanditAvailabilityPage() {
  const { panditId = "" } = useParams();
  // The dialogs and the check of one Pandit must not stay open over another one.
  return <PanditAvailability key={panditId} panditId={panditId} />;
}

function PanditAvailability({ panditId }: { panditId: string }) {
  const pandit = usePandit(panditId);
  const schedule = useSchedule("admin", panditId);
  const error = pandit.error ?? schedule.error;
  const missing = isNotFound(pandit.error) || isNotFound(schedule.error);
  const name = pandit.data?.profile.displayName;
  return (
    <>
      <PageBreadcrumbs
        parents={[
          { label: "Pandits", to: panditsPath },
          ...(name && !missing ? [{ label: name, to: panditPath(panditId) }] : []),
        ]}
        current="Availability"
      />
      {!missing && pandit.data && schedule.data ? (
        <>
          <PageHeader
            title={`Availability of ${name}`}
            description="Working hours, exceptions, service area and Poojas."
          />
          {error ? outdated : null}
          <AdminSchedule pandit={pandit.data} schedule={schedule.data} />
        </>
      ) : error ? (
        <ErrorState
          title={missing ? "Pandit not found" : "Could not load the availability"}
          error={error}
          onRetry={() => {
            void pandit.refetch();
            void schedule.refetch();
          }}
        />
      ) : (
        <TableSkeleton label="Loading the availability" />
      )}
    </>
  );
}

function AdminSchedule({ pandit, schedule }: { pandit: AdminPandit; schedule: PanditSchedule }) {
  const { dialog, open, close, notice } = useDialogs();
  return (
    <>
      <ScheduleOverview
        schedule={schedule}
        providerStatus={pandit.provider.status}
        verificationStatus={pandit.verification.status}
        onEdit={() => open({ action: "settings", schedule })}
      >
        {pandit.missing.length > 0 ? (
          <InfoNotice>
            There are no free times yet. Still missing:{" "}
            {pandit.missing.map((code) => labelOf(missingLabels, code)).join(", ")}. You can enter
            everything below already.
          </InfoNotice>
        ) : null}
      </ScheduleOverview>
      <WeeklyHoursSection schedule={schedule} onEdit={() => open({ action: "hours", schedule })} />
      <ExceptionsSection
        schedule={schedule}
        onAdd={() => open({ action: "add", schedule })}
        onRemove={(entry) => open({ action: "remove", schedule, entry })}
      />
      <ServiceAreaSection schedule={schedule} onEdit={() => open({ action: "area", schedule })} />
      <PerformedPoojasSection
        schedule={schedule}
        onEdit={() => open({ action: "poojas", schedule })}
      />
      <AvailabilityCheckSection schedule={schedule} />
      <ScheduleHistorySection panditId={schedule.panditId} />
      {dialog?.action === "hours" ? (
        <WeeklyHoursDialog side="admin" schedule={dialog.schedule} onClose={close} />
      ) : dialog?.action === "add" ? (
        <AddEntryDialog side="admin" schedule={dialog.schedule} onClose={close} />
      ) : dialog?.action === "remove" ? (
        <RemoveEntryDialog
          side="admin"
          schedule={dialog.schedule}
          entry={dialog.entry}
          onClose={close}
        />
      ) : dialog?.action === "settings" ? (
        <SettingsDialog schedule={dialog.schedule} onClose={close} />
      ) : dialog?.action === "area" ? (
        <ServiceAreaDialog schedule={dialog.schedule} onClose={close} />
      ) : dialog?.action === "poojas" ? (
        <PerformedPoojasDialog schedule={dialog.schedule} onClose={close} />
      ) : null}
      {notice}
    </>
  );
}

/** The own schedule of a Pandit. Hours and exceptions can be changed; everything else is set by Dharma. */
export function MySchedulePage() {
  const own = useOwnPandits();
  return (
    <>
      <PageHeader
        title="Working times"
        description="When you work. Ceremonies are only planned within these times."
      />
      {own.isPending ? (
        <TableSkeleton label="Loading your working times" />
      ) : own.isError ? (
        <ErrorState error={own.error} onRetry={() => void own.refetch()} />
      ) : own.data.length === 0 ? (
        <EmptyState
          title="No profile is linked to your account"
          message="Contact Dharma support if you expected one."
        />
      ) : (
        own.data.map((pandit) => <OwnSchedule key={pandit.id} pandit={pandit} />)
      )}
    </>
  );
}

function OwnSchedule({ pandit }: { pandit: OwnPandit }) {
  const query = useSchedule("partner", pandit.id);
  const { dialog, open, close, notice } = useDialogs();
  const schedule = isNotFound(query.error) ? undefined : query.data;
  if (!schedule)
    return query.isPending ? (
      <TableSkeleton label="Loading your working times" />
    ) : (
      <ErrorState error={query.error} onRetry={() => void query.refetch()} />
    );
  return (
    <>
      {query.isError ? outdated : null}
      <WeeklyHoursSection schedule={schedule} onEdit={() => open({ action: "hours", schedule })} />
      <ExceptionsSection
        schedule={schedule}
        onAdd={() => open({ action: "add", schedule })}
        onRemove={(entry) => open({ action: "remove", schedule, entry })}
      />
      <ScheduleOverview
        schedule={schedule}
        providerStatus={pandit.providerStatus}
        verificationStatus={pandit.verificationStatus}
      >
        <Typography variant="body2" color="text.secondary" sx={{ mb: 1 }}>
          Dharma sets the time zone, the travel pause, the PIN codes and the Poojas. Contact Dharma
          support to change them.
        </Typography>
      </ScheduleOverview>
      <ServiceAreaSection schedule={schedule} />
      <PerformedPoojasSection schedule={schedule} />
      {dialog?.action === "hours" ? (
        <WeeklyHoursDialog side="partner" schedule={dialog.schedule} onClose={close} />
      ) : dialog?.action === "add" ? (
        <AddEntryDialog side="partner" schedule={dialog.schedule} onClose={close} />
      ) : dialog?.action === "remove" ? (
        <RemoveEntryDialog
          side="partner"
          schedule={dialog.schedule}
          entry={dialog.entry}
          onClose={close}
        />
      ) : null}
      {notice}
    </>
  );
}
