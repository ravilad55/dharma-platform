import type { ReactNode } from "react";

import { labelOf, outletKindLabels } from "../labels";
import { Facts, Section } from "../Section";
import type { FoodOutletCommon } from "../types";

export function OutletProfile({
  outlet: { kind, profile },
  actions,
}: {
  outlet: FoodOutletCommon;
  actions?: ReactNode;
}) {
  const address = [
    profile.addressLine1,
    profile.addressLine2,
    `${profile.postalCode} ${profile.city}`,
    `${profile.state}, ${profile.country}`,
  ];
  return (
    <Section title="Profile" actions={actions}>
      <Facts
        items={[
          ["Kind", labelOf(outletKindLabels, kind)],
          ["Description", profile.description],
          ["Contact phone", profile.contactPhone],
          ["Address", address.filter(Boolean).join("\n")],
        ]}
      />
    </Section>
  );
}
