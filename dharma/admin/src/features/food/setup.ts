import { formatDay } from "./time";
import type { FoodOutletCommon } from "./types";

export interface SetupStep {
  label: string;
  done: boolean;
  detail?: string;
}

/** What is stored for an outlet and what is missing. Whether that is enough is decided by the server. */
export function outletSetup(
  outlet: FoodOutletCommon,
  licenceExpiresOn: string | null,
): SetupStep[] {
  return [
    { label: "Business approved", done: outlet.businessStatus === "approved" },
    { label: "Services set", done: outlet.services !== null },
    { label: "Opening hours set", done: Boolean(outlet.hours?.length) },
    {
      label: "FSSAI licence verified",
      done: licenceExpiresOn !== null,
      detail: licenceExpiresOn ? `Last valid day: ${formatDay(licenceExpiresOn)}` : undefined,
    },
    { label: "Activated by an administrator", done: outlet.status === "active" },
  ];
}
