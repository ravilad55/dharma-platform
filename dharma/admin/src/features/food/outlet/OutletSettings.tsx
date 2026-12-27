import Alert from "@mui/material/Alert";
import Button from "@mui/material/Button";
import Stack from "@mui/material/Stack";
import Typography from "@mui/material/Typography";
import { useState } from "react";

import type { OutletSettingsApi } from "../api";
import { type CloseDialog, ConfirmChange } from "../ChangeDialog";
import { dayLabels, days, labelOf, orderStateLabels, sortedByDay } from "../labels";
import { Facts, Section } from "../Section";
import { formatInstant } from "../time";
import type { FoodClosure, FoodOrderState, FoodOutlet, FoodOutletCommon } from "../types";
import { ClosureDialog } from "./ClosureDialog";
import { DeliveryAreaDialog } from "./DeliveryAreaDialog";
import { HoursDialog } from "./HoursDialog";
import { PauseDialog } from "./PauseDialog";
import { ServicesDialog } from "./ServicesDialog";

/** Each dialog keeps the outlet as it was when the dialog opened: that version is the one it sends. */
type OpenDialog = { outlet: FoodOutlet } & (
  | { kind: "services" | "delivery-area" | "hours" | "closure" | "pause" | "resume" }
  | { kind: "cancel-closure"; closure: FoodClosure }
);

function describeServices({ kind, services }: FoodOutletCommon) {
  if (!services) return "Not set yet";
  const offered = [
    services.dineIn && "Dine-in",
    services.takeaway && "Takeaway",
    services.delivery && "Delivery",
  ].filter(Boolean);
  return `${offered.join(", ")}${kind === "cloud_kitchen" ? " (a cloud kitchen has no dine-in)" : ""}`;
}

function describeHours(hours: NonNullable<FoodOutletCommon["hours"]>): [string, string][] {
  const sorted = sortedByDay(hours);
  return days.map((day) => {
    const periods = sorted.filter((period) => period.day === day);
    const text = periods.map(({ opensAt, closesAt }) => {
      const nextDay = closesAt <= opensAt && closesAt !== "00:00" ? " (next day)" : "";
      return `${opensAt} to ${closesAt === "00:00" ? "24:00" : closesAt}${nextDay}`;
    });
    return [dayLabels[day], text.join("\n") || "Closed"];
  });
}

type SetDeliveryArea = (outlet: FoodOutlet, postalCodes: string[]) => Promise<unknown>;

function OrderState({ state }: { state: FoodOrderState }) {
  return (
    <Typography component="span" color={state === "accepted" ? "success.dark" : "text.primary"}>
      {labelOf(orderStateLabels, state)}
    </Typography>
  );
}

/**
 * How an outlet operates: orders, pause, services, opening hours and closures. The same for
 * administrators and members; what the user may change here is decided by the server, and `mayManage`
 * and `mayPause` only leave out what it would refuse.
 */
export function OutletSettings({
  outlet,
  api,
  setDeliveryArea,
  mayManage,
  mayPause,
  notify,
}: {
  outlet: FoodOutlet;
  api: OutletSettingsApi;
  /** Only for members. Without it, the delivery area can only be read. */
  setDeliveryArea?: SetDeliveryArea;
  mayManage: boolean;
  mayPause: boolean;
  notify: CloseDialog;
}) {
  const [dialog, setDialog] = useState<OpenDialog | null>(null);
  const close: CloseDialog = (notice) => {
    setDialog(null);
    notify(notice);
  };
  const { closures, deliveryPostalCodes, hours, orders, pause, profile, services } = outlet.outlet;
  const deliversNowhere = services?.delivery === true && deliveryPostalCodes.length === 0;
  const timeZone = profile.timeZoneId;
  const at = (value: string) => formatInstant(value, timeZone);
  const open = (kind: Exclude<OpenDialog["kind"], "cancel-closure">, label: string) => (
    <Button size="small" variant="outlined" onClick={() => setDialog({ kind, outlet })}>
      {label}
    </Button>
  );

  return (
    <>
      <Section
        title="Orders and pause"
        actions={
          mayPause ? (
            <>
              {/* A pause whose time is over stays stored until somebody resumes or pauses again. */}
              {pause.pausedAtUtc ? open("resume", "Resume") : null}
              {open("pause", pause.isPaused ? "Change the pause" : "Pause")}
            </>
          ) : null
        }
      >
        {pause.isPaused ? (
          <Alert severity="warning" role="note" sx={{ mb: 2 }}>
            {pause.pausedUntilUtc
              ? `Paused until ${at(pause.pausedUntilUtc)}.`
              : "Paused until somebody resumes."}
          </Alert>
        ) : null}
        <Facts
          items={[
            ["Takeaway orders", <OrderState key="takeaway" state={orders.takeaway} />],
            [
              "Delivery orders",
              // The order rules of the server do not know the PIN codes.
              deliversNowhere && orders.delivery === "accepted" ? (
                "No delivery PIN codes"
              ) : (
                <OrderState key="delivery" state={orders.delivery} />
              ),
            ],
            ["Customers can find it", orders.isDiscoverable ? "Yes" : "No"],
          ]}
        />
      </Section>

      <Section
        title="Services"
        actions={mayManage ? open("services", services ? "Change services" : "Set services") : null}
      >
        <Typography>{describeServices(outlet.outlet)}</Typography>
      </Section>

      <Section
        title="Delivery PIN codes"
        actions={
          mayManage && setDeliveryArea
            ? open(
                "delivery-area",
                deliveryPostalCodes.length ? "Change PIN codes" : "Set PIN codes",
              )
            : null
        }
      >
        {deliversNowhere ? (
          <Alert severity="warning" role="note">
            Delivery is offered, but there are no PIN codes. The outlet delivers nowhere until they
            are set.
          </Alert>
        ) : deliveryPostalCodes.length === 0 ? (
          <Typography color="text.secondary">Not set yet.</Typography>
        ) : (
          <>
            <Typography sx={{ overflowWrap: "anywhere" }}>
              {deliveryPostalCodes.join(", ")}
            </Typography>
            <Typography variant="body2" color="text.secondary" sx={{ mt: 1 }}>
              {deliveryPostalCodes.length} PIN {deliveryPostalCodes.length === 1 ? "code" : "codes"}
              {services?.delivery ? "" : ". Not used while delivery is not offered"}
            </Typography>
          </>
        )}
      </Section>

      <Section
        title="Opening hours"
        actions={mayManage ? open("hours", hours ? "Change hours" : "Set hours") : null}
      >
        {hours ? (
          <Facts items={describeHours(hours)} />
        ) : (
          <Typography color="text.secondary">Not set yet.</Typography>
        )}
        <Typography variant="body2" color="text.secondary" sx={{ mt: 1 }}>
          Time zone: {timeZone}
        </Typography>
      </Section>

      <Section title="Closures" actions={mayManage ? open("closure", "Add closure") : null}>
        {closures.length === 0 ? (
          <Typography color="text.secondary">No closures are planned.</Typography>
        ) : (
          <Stack component="ul" spacing={1} sx={{ m: 0, p: 0, listStyle: "none" }}>
            {closures.map((closure) => {
              const period = `${at(closure.startsAtUtc)} to ${at(closure.endsAtUtc)}`;
              return (
                <Stack
                  key={closure.id}
                  component="li"
                  direction="row"
                  spacing={1}
                  sx={{ alignItems: "center", flexWrap: "wrap" }}
                >
                  <Typography sx={{ flex: "1 1 240px", overflowWrap: "anywhere" }}>
                    {period}
                    {closure.reason ? `: ${closure.reason}` : ""}
                  </Typography>
                  {mayManage ? (
                    <Button
                      size="small"
                      color="error"
                      aria-label={`Cancel the closure ${period}`}
                      onClick={() => setDialog({ kind: "cancel-closure", outlet, closure })}
                    >
                      Cancel closure
                    </Button>
                  ) : null}
                </Stack>
              );
            })}
          </Stack>
        )}
      </Section>

      {dialog ? (
        <SettingsDialog
          dialog={dialog}
          api={api}
          setDeliveryArea={setDeliveryArea}
          onClose={close}
        />
      ) : null}
    </>
  );
}

function SettingsDialog({
  dialog,
  api,
  setDeliveryArea,
  onClose,
}: {
  dialog: OpenDialog;
  api: OutletSettingsApi;
  setDeliveryArea?: SetDeliveryArea;
  onClose: CloseDialog;
}) {
  const { outlet } = dialog;
  const timeZone = outlet.outlet.profile.timeZoneId;
  const pause = { id: outlet.id, version: outlet.outlet.pause.version };
  switch (dialog.kind) {
    case "services":
      return (
        <ServicesDialog
          outlet={outlet}
          run={(services) => api.setServices(outlet, services)}
          onClose={onClose}
        />
      );
    case "delivery-area":
      return setDeliveryArea ? (
        <DeliveryAreaDialog
          outlet={outlet}
          run={(postalCodes) => setDeliveryArea(outlet, postalCodes)}
          onClose={onClose}
        />
      ) : null;
    case "hours":
      return (
        <HoursDialog
          outlet={outlet}
          run={(periods) => api.setHours(outlet, periods)}
          onClose={onClose}
        />
      );
    case "closure":
      return (
        <ClosureDialog
          timeZone={timeZone}
          run={(closure) => api.addClosure(outlet, closure)}
          onClose={onClose}
        />
      );
    case "cancel-closure":
      return (
        <ConfirmChange
          title="Cancel this closure?"
          submitLabel="Cancel closure"
          run={() => api.cancelClosure(outlet, dialog.closure.id)}
          done="The closure was cancelled."
          onClose={onClose}
        >
          The outlet follows its opening hours again in this time.
        </ConfirmChange>
      );
    case "pause":
      return (
        <PauseDialog
          timeZone={timeZone}
          run={(until) => api.pause(pause, until)}
          onClose={onClose}
        />
      );
    case "resume":
      return (
        <ConfirmChange
          title="Resume the outlet?"
          submitLabel="Resume"
          run={() => api.resume(pause)}
          done="The outlet is no longer paused."
          onClose={onClose}
        >
          The pause ends now. Orders are possible when nothing else prevents them.
        </ConfirmChange>
      );
  }
}
