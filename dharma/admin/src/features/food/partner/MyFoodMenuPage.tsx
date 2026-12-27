import Alert from "@mui/material/Alert";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import MuiMenuItem from "@mui/material/MenuItem";
import Stack from "@mui/material/Stack";
import TextField from "@mui/material/TextField";
import { useState } from "react";
import { useNavigate, useParams } from "react-router";

import { getErrorCode } from "@/api/errors";
import { PageBreadcrumbs } from "@/components/PageBreadcrumbs";
import { PageHeader } from "@/components/PageHeader";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";

import { type CloseDialog, ConfirmChange } from "../ChangeDialog";
import { useOwnFoodBusinesses, useOwnFoodOutlet, useOwnFoodOutlets } from "../hooks";
import type { PartnerMenuApi } from "../menu/api";
import { AvailabilityDialog } from "../menu/AvailabilityDialog";
import { CategoryDialog, CopyMenuDialog, ItemImageDialog, OrderDialog } from "../menu/dialogs";
import { useOwnMenu, usePartnerMenuApi } from "../menu/hooks";
import { ItemDialog } from "../menu/ItemDialog";
import { type MenuAction, MenuView } from "../menu/MenuView";
import type { FoodMenu } from "../menu/types";
import { isNotFound, outletPermissions } from "../rules";
import type { FoodOutletListItem } from "../types";
import { useNotice } from "../useNotice";
import { ownMenuPath, ownOutletPath, ownOutletsPath } from "./paths";

/** The menu of one outlet. The key makes sure that nothing of another outlet stays on the screen. */
export function MyFoodMenuPage() {
  const { outletId = "" } = useParams();
  return <OwnMenu key={outletId} outletId={outletId} />;
}

type OpenDialog =
  | { kind: "create" }
  | { kind: "copy" }
  /** The menu as it was when the dialog was opened: its version is the one the user saw. */
  | ((MenuAction | { kind: "publish" | "unpublish" }) & { menu: FoodMenu });

function OwnMenu({ outletId }: { outletId: string }) {
  const navigate = useNavigate();
  const outletQuery = useOwnFoodOutlet(outletId);
  const businesses = useOwnFoodBusinesses();
  const query = useOwnMenu(outletId);
  const outlet = isNotFound(outletQuery.error) ? undefined : outletQuery.data;
  const siblings = useOwnFoodOutlets(outlet?.businessId);
  const api = usePartnerMenuApi(outletId);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [dialog, setDialog] = useState<OpenDialog | null>(null);
  const { notice, notify } = useNotice();
  const close: CloseDialog = (message) => {
    setDialog(null);
    notify(message);
  };

  if (!outlet) {
    return (
      <>
        <PageBreadcrumbs
          parents={[{ label: "My outlets", to: "/partner/food/outlets" }]}
          current="Menu"
        />
        {outletQuery.isPending ? (
          <TableSkeleton label="Loading the outlet" />
        ) : isNotFound(outletQuery.error) ? (
          <EmptyState
            title="Outlet not available"
            message="It does not exist, or you have no access to it."
          />
        ) : (
          <ErrorState
            title="Could not load this outlet"
            error={outletQuery.error}
            onRetry={() => void outletQuery.refetch()}
          />
        )}
      </>
    );
  }

  const business = businesses.data?.find(({ id }) => id === outlet.businessId);
  const permissions = outletPermissions(business?.role);
  const rejected = outlet.outlet.businessStatus === "rejected";
  const mayManage = permissions.mayManage && !rejected;
  const { name } = outlet.outlet.profile;
  const others = (siblings.data ?? []).filter(
    ({ id, isArchived }) => id !== outletId && !isArchived,
  );
  const hasNoMenu = getErrorCode(query.error) === "menu_not_found";
  const menu = isNotFound(query.error) ? undefined : query.data;
  const isEmpty = menu?.categories.length === 0 && menu.items.length === 0;
  const copyButton =
    others.length > 0 ? (
      <Button variant="outlined" onClick={() => setDialog({ kind: "copy" })}>
        Copy from another outlet
      </Button>
    ) : null;

  return (
    <>
      <PageBreadcrumbs
        parents={[
          { label: "My outlets", to: ownOutletsPath(outlet.businessId) },
          { label: name, to: ownOutletPath(outletId) },
        ]}
        current="Menu"
      />
      <PageHeader
        title={`Menu of ${name}`}
        description={business?.displayName}
        actions={
          mayManage && menu ? (
            <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: "wrap" }}>
              {isEmpty ? copyButton : null}
              {menu.status === "draft" ? (
                <Button variant="contained" onClick={() => setDialog({ kind: "publish", menu })}>
                  Publish
                </Button>
              ) : (
                <Button
                  variant="outlined"
                  color="error"
                  onClick={() => setDialog({ kind: "unpublish", menu })}
                >
                  Unpublish
                </Button>
              )}
            </Stack>
          ) : null
        }
      />
      {others.length > 0 ? (
        <TextField
          select
          size="small"
          label="Outlet"
          value={outletId}
          onChange={(event) => void navigate(ownMenuPath(event.target.value))}
          sx={{ mb: 2, maxWidth: 360 }}
        >
          <MuiMenuItem value={outletId}>{name}</MuiMenuItem>
          {others.map((other) => (
            <MuiMenuItem key={other.id} value={other.id}>
              {other.name}
            </MuiMenuItem>
          ))}
        </TextField>
      ) : null}
      {rejected ? (
        <Alert severity="info" role="note" sx={{ mb: 2 }}>
          The application of this business was rejected, so the menu cannot be changed.
        </Alert>
      ) : null}
      {menu ? (
        <MenuView
          menu={menu}
          selectedId={selectedId}
          onSelect={setSelectedId}
          mayManage={mayManage}
          maySetAvailability={permissions.mayPause && !rejected}
          onAction={(action) => setDialog({ ...action, menu })}
        />
      ) : query.isPending ? (
        <TableSkeleton label="Loading the menu" />
      ) : hasNoMenu ? (
        <Card sx={{ pb: mayManage ? 4 : 0 }}>
          <EmptyState
            title="No menu yet"
            message={
              mayManage
                ? "Start with an empty menu, or copy the menu of another outlet. It stays a draft until you publish it."
                : "An owner or manager has to create it."
            }
          />
          {mayManage ? (
            <Stack
              direction="row"
              spacing={1}
              useFlexGap
              sx={{ flexWrap: "wrap", justifyContent: "center" }}
            >
              <Button variant="contained" onClick={() => setDialog({ kind: "create" })}>
                Start a menu
              </Button>
              {copyButton}
            </Stack>
          ) : null}
        </Card>
      ) : (
        <ErrorState
          title="Could not load the menu"
          error={query.error}
          onRetry={() => void query.refetch()}
        />
      )}
      {dialog ? (
        <MenuDialog
          dialog={dialog}
          api={api}
          sources={others}
          onCategory={setSelectedId}
          onClose={close}
        />
      ) : null}
      {notice}
    </>
  );
}

function MenuDialog({
  dialog,
  api,
  sources,
  onCategory,
  onClose,
}: {
  dialog: OpenDialog;
  api: PartnerMenuApi;
  sources: FoodOutletListItem[];
  /** Shows the category in which something was saved. */
  onCategory: (id: string) => void;
  onClose: CloseDialog;
}) {
  switch (dialog.kind) {
    case "create":
      return (
        <ConfirmChange
          title="Start a menu?"
          submitLabel="Start"
          run={() => api.create()}
          done="The menu was created as a draft."
          onClose={onClose}
        >
          The menu starts empty and as a draft. Customers do not see it before you publish it.
        </ConfirmChange>
      );
    case "copy":
      return <CopyMenuDialog api={api} sources={sources} onClose={onClose} />;
    case "publish":
      return (
        <ConfirmChange
          title="Publish the menu?"
          submitLabel="Publish"
          run={() => api.publish(dialog.menu.version)}
          done="The menu is published."
          onClose={onClose}
        >
          From then on every change of the menu counts as soon as it is saved.
        </ConfirmChange>
      );
    case "unpublish":
      return (
        <ConfirmChange
          title="Unpublish the menu?"
          submitLabel="Unpublish"
          tone="danger"
          run={() => api.unpublish(dialog.menu.version)}
          done="The menu is a draft again."
          onClose={onClose}
        >
          The menu becomes a draft again and is not visible to customers. Nothing in it is lost.
        </ConfirmChange>
      );
    case "add-category":
    case "edit-category":
      return (
        <CategoryDialog
          api={api}
          category={dialog.kind === "edit-category" ? dialog.category : undefined}
          onSaved={(saved) => {
            onCategory(saved.id);
            onClose(`${saved.name} was saved.`);
          }}
          onClose={onClose}
        />
      );
    case "order-categories":
      return (
        <OrderDialog
          title="Order categories"
          entries={dialog.menu.categories}
          run={(ids) => api.orderCategories(dialog.menu.version, ids)}
          done="The order of the categories was saved."
          onClose={onClose}
        />
      );
    case "order-items": {
      const { id, name } = dialog.category;
      return (
        <OrderDialog
          title={`Order dishes in ${name}`}
          entries={dialog.menu.items.filter(({ categoryId }) => categoryId === id)}
          run={(ids) => api.orderItems(dialog.menu.version, id, ids)}
          done="The order of the dishes was saved."
          onClose={onClose}
        />
      );
    }
    case "delete-category":
      return (
        <ConfirmChange
          title={`Delete ${dialog.category.name}?`}
          submitLabel="Delete category"
          tone="danger"
          run={() => api.deleteCategory(dialog.category)}
          done={`${dialog.category.name} was deleted.`}
          onClose={onClose}
        >
          Only a category without dishes can be deleted. Move its dishes to another category or
          delete them first.
        </ConfirmChange>
      );
    case "add-item":
    case "edit-item":
      return (
        <ItemDialog
          api={api}
          item={dialog.kind === "edit-item" ? dialog.item : undefined}
          categories={dialog.menu.categories}
          categoryId={dialog.kind === "add-item" ? dialog.categoryId : dialog.item.categoryId}
          onSaved={(saved) => {
            onCategory(saved.categoryId);
            onClose(`${saved.name} was saved.`);
          }}
          onClose={onClose}
        />
      );
    case "delete-item":
      return (
        <ConfirmChange
          title={`Delete ${dialog.item.name}?`}
          submitLabel="Delete dish"
          tone="danger"
          run={() => api.deleteItem(dialog.item)}
          done={`${dialog.item.name} was deleted.`}
          onClose={onClose}
        >
          The dish disappears from this menu for good. If it is only missing for a while, mark it as
          sold out or inactive instead.
        </ConfirmChange>
      );
    case "image":
      return <ItemImageDialog api={api} item={dialog.item} onClose={onClose} />;
    case "remove-image":
      return (
        <ConfirmChange
          title={`Remove the picture of ${dialog.item.name}?`}
          submitLabel="Remove picture"
          tone="danger"
          run={() => api.removeImage(dialog.item)}
          done="The picture was removed."
          onClose={onClose}
        >
          The dish stays on the menu without a picture.
        </ConfirmChange>
      );
    case "availability":
      return <AvailabilityDialog api={api} item={dialog.item} onClose={() => onClose()} />;
  }
}
