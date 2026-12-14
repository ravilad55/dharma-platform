import Button from "@mui/material/Button";
import { screen } from "@testing-library/react";

import { PortalRole } from "@/features/auth/roles";
import { renderAsSignedIn } from "@/test/render";

import { PermissionAction, PermissionGate } from "./PermissionGate";

const admin = [PortalRole.Admin] as const;

function Controls({ blockedReason }: { blockedReason?: string }) {
  return (
    <>
      <PermissionGate allowed={admin} fallback={<p>Read only</p>}>
        <p>Admin tools</p>
      </PermissionGate>
      <PermissionAction allowed={admin} blockedReason={blockedReason}>
        {(disabled) => <Button disabled={disabled}>Grant role</Button>}
      </PermissionAction>
    </>
  );
}

describe("PermissionGate and PermissionAction", () => {
  it("show enabled actions to permitted users", async () => {
    renderAsSignedIn(<Controls />, [PortalRole.Admin]);
    expect(await screen.findByText("Admin tools")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Grant role" })).toBeEnabled();
  });

  it("hide gated content and disable actions for other roles, with a reason", async () => {
    renderAsSignedIn(<Controls />, [PortalRole.PoojaShop]);
    expect(await screen.findByText("Read only")).toBeInTheDocument();
    expect(screen.queryByText("Admin tools")).toBeNull();
    expect(screen.getByRole("button", { name: "Grant role" })).toBeDisabled();
    expect(screen.getByLabelText("You do not have permission to do this.")).toBeInTheDocument();
  });

  it("disable an action blocked by a business rule even for permitted users", async () => {
    renderAsSignedIn(<Controls blockedReason="You cannot grant roles to yourself." />, [
      PortalRole.Admin,
    ]);
    expect(await screen.findByRole("button", { name: "Grant role" })).toBeDisabled();
    expect(screen.getByLabelText("You cannot grant roles to yourself.")).toBeInTheDocument();
  });
});
