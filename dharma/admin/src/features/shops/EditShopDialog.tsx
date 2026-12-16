import { zodResolver } from "@hookform/resolvers/zod";
import Typography from "@mui/material/Typography";
import { useForm } from "react-hook-form";

import { FormDialog } from "@/components/FormDialog";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";
import { ErrorState, TableSkeleton } from "@/components/StateViews";

import { describeOwner } from "./format";
import { useShopForEditing, useUpdateShop } from "./hooks";
import {
  isStaleVersion,
  shopProfileFields,
  shopProfileSchema,
  type ShopProfileValues,
} from "./rules";
import { ShopProfileFields } from "./ShopProfileFields";
import type { ShopView } from "./types";
import { VersionConflictAlert } from "./VersionConflictAlert";

const emptyProfile: ShopProfileValues = {
  name: "",
  description: "",
  contactPhone: "",
  contactEmail: "",
  city: "",
};

function profileOf(shop: ShopView): ShopProfileValues {
  return {
    name: shop.name,
    description: shop.description ?? "",
    contactPhone: shop.contactPhone ?? "",
    contactEmail: shop.contactEmail ?? "",
    city: shop.city ?? "",
  };
}

/**
 * Edits a shop's profile. The list does not carry contact details, so the form first reads the shop;
 * its version is sent with the change. When another administrator changed the shop in the meantime
 * (412), nothing is saved and the form can be reloaded with the latest details.
 */
export function EditShopDialog({
  shopId,
  shopName,
  onClose,
}: {
  shopId: string;
  shopName: string;
  onClose: (notice?: string) => void;
}) {
  const shop = useShopForEditing(shopId);
  const save = useUpdateShop();
  const current = shop.data;
  const form = useForm<ShopProfileValues>({
    resolver: zodResolver(shopProfileSchema),
    defaultValues: emptyProfile,
    values: current ? profileOf(current) : undefined,
  });
  const stale = isStaleVersion(save.error);

  const submit = form.handleSubmit((values) => {
    if (!current) return;
    save.mutate(
      {
        shop: current,
        input: {
          name: values.name,
          description: values.description || null,
          contactPhone: values.contactPhone || null,
          contactEmail: values.contactEmail || null,
          city: values.city || null,
        },
      },
      {
        onSuccess: (saved) => onClose(`${saved.name} was saved.`),
        onError: (error) => applyServerFieldErrors(error, form.setError, shopProfileFields),
      },
    );
  });

  const reload = async () => {
    const latest = await shop.refetch();
    if (latest.isSuccess) save.reset();
  };

  return (
    <FormDialog
      open
      title={`Edit ${current?.name ?? shopName}`}
      submitLabel="Save changes"
      pending={save.isPending}
      submitDisabled={!current || shop.isFetching}
      error={stale ? undefined : save.error}
      onSubmit={submit}
      onClose={() => onClose()}
    >
      {current ? (
        <>
          {stale ? (
            <VersionConflictAlert
              onReload={() => void reload()}
              reloading={shop.isFetching}
              reloadError={shop.isRefetchError ? shop.error : undefined}
            />
          ) : null}
          <Typography variant="body2" color="text.secondary">
            {current.operatedBy === "dharma"
              ? "Run by Dharma administrators, without an owner."
              : `Partner shop owned by ${describeOwner(current)}.`}{" "}
            Use Change ownership to change this.
          </Typography>
          <ShopProfileFields control={form.control} />
        </>
      ) : shop.isPending ? (
        <TableSkeleton label="Loading shop details" rows={5} />
      ) : (
        <ErrorState
          error={shop.error}
          onRetry={() => void shop.refetch()}
          title="Could not load this shop"
        />
      )}
    </FormDialog>
  );
}
