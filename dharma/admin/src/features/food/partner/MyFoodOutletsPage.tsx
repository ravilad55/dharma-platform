import AddIcon from "@mui/icons-material/Add";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import { useState } from "react";
import { useNavigate } from "react-router";

import { PageHeader } from "@/components/PageHeader";

import { foodPartnerApi } from "../api";
import { useOwnFoodOutlets } from "../hooks";
import { OutletDialog } from "../OutletDialog";
import { OutletTable } from "../OutletTable";
import { PartnerBusinessGate } from "./PartnerBusinessGate";
import { ownOutletPath } from "./paths";
import { useSelectedBusiness } from "./useSelectedBusiness";

/** An owner sees every outlet of the business, a manager and kitchen staff the assigned ones. */
export function MyFoodOutletsPage() {
  const navigate = useNavigate();
  const selection = useSelectedBusiness();
  const [creatingIn, setCreatingIn] = useState<string | null>(null);
  const { selected } = selection;
  const outlets = useOwnFoodOutlets(selected?.id);
  const mayCreate = selected?.role === "owner" && selected.status !== "rejected";

  return (
    <>
      <PageHeader
        title="My outlets"
        description={selected?.displayName}
        actions={
          mayCreate ? (
            <Button
              variant="contained"
              startIcon={<AddIcon />}
              onClick={() => setCreatingIn(selected.id)}
            >
              New outlet
            </Button>
          ) : null
        }
      />
      <PartnerBusinessGate selection={selection}>
        {(business) => (
          <Card>
            <OutletTable
              outlets={outlets}
              pathOf={(outlet) => ownOutletPath(outlet.id)}
              emptyMessage={
                business.role === "owner"
                  ? "Create the first outlet of this business."
                  : "No outlet is assigned to you."
              }
            />
          </Card>
        )}
      </PartnerBusinessGate>
      {creatingIn ? (
        <OutletDialog
          run={(input) => foodPartnerApi.createOutlet(creatingIn, input)}
          onSaved={(id) => void navigate(ownOutletPath(id))}
          onClose={() => setCreatingIn(null)}
        />
      ) : null}
    </>
  );
}
