import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import FormControlLabel from "@mui/material/FormControlLabel";
import MuiMenuItem from "@mui/material/MenuItem";
import Switch from "@mui/material/Switch";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { useState } from "react";
import { Controller, useForm } from "react-hook-form";

import { FormTextField } from "@/components/FormTextField";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";
import { acceptedImageTypes, validateImageFile } from "@/features/catalog/imageRules";

import { ChangeDialog, type CloseDialog } from "../ChangeDialog";
import { useFoodChange } from "../hooks";
import { emptyToNull } from "../rules";
import type { FoodOutletListItem } from "../types";
import type { PartnerMenuApi } from "./api";
import { MoveButtons } from "./MoveButtons";
import { categorySchema, type CategoryValues } from "./rules";
import type { MenuCategory, MenuItem } from "./types";
import { VegetarianConfirmation } from "./VegetarianConfirmation";

export function CategoryDialog({
  api,
  category,
  onSaved,
  onClose,
}: {
  api: PartnerMenuApi;
  /** Undefined for a new one. */
  category?: MenuCategory;
  onSaved: (saved: MenuCategory) => void;
  onClose: CloseDialog;
}) {
  const change = useFoodChange((values: CategoryValues) => {
    const input = { ...values, description: emptyToNull(values.description) };
    return category ? api.updateCategory(category, input) : api.addCategory(input);
  });
  const form = useForm<CategoryValues>({
    resolver: zodResolver(categorySchema),
    defaultValues: {
      name: category?.name ?? "",
      description: category?.description ?? "",
      isActive: category?.isActive ?? true,
    },
  });
  return (
    <ChangeDialog
      title={category ? `Edit ${category.name}` : "New category"}
      submitLabel={category ? "Save category" : "Add category"}
      change={change}
      creates={!category}
      onSubmit={form.handleSubmit((values) =>
        change.mutate(values, {
          onSuccess: onSaved,
          onError: (error) => applyServerFieldErrors(error, form.setError, ["name", "description"]),
        }),
      )}
      onClose={onClose}
    >
      <FormTextField control={form.control} name="name" label="Name" required />
      <FormTextField
        control={form.control}
        name="description"
        label="Description"
        multiline
        minRows={2}
        helperText="Optional."
      />
      <Controller
        control={form.control}
        name="isActive"
        render={({ field }) => (
          <FormControlLabel
            label="Active: customers see this category"
            control={<Switch checked={field.value} onChange={field.onChange} />}
          />
        )}
      />
    </ChangeDialog>
  );
}

/** Puts categories or dishes into a new order. */
export function OrderDialog({
  title,
  entries,
  run,
  done,
  onClose,
}: {
  title: string;
  entries: { id: string; name: string }[];
  run: (ids: string[]) => Promise<unknown>;
  done: string;
  onClose: CloseDialog;
}) {
  const change = useFoodChange(run);
  const [order, setOrder] = useState(entries);
  const move = (from: number, to: number) =>
    setOrder((now) => {
      const next = now.filter((_, index) => index !== from);
      next.splice(to, 0, now[from]!);
      return next;
    });
  return (
    <ChangeDialog
      title={title}
      submitLabel="Save order"
      change={change}
      submitDisabled={order.every((entry, index) => entry.id === entries[index]?.id)}
      onSubmit={(event) => {
        event.preventDefault();
        change.mutate(
          order.map(({ id }) => id),
          { onSuccess: () => onClose(done) },
        );
      }}
      onClose={onClose}
    >
      <Box component="ol" aria-label="Order" sx={{ m: 0, p: 0, listStyle: "none" }}>
        {order.map((entry, index) => (
          <Box
            component="li"
            key={entry.id}
            sx={{
              display: "flex",
              alignItems: "center",
              borderBottom: 1,
              borderColor: "divider",
              py: 0.5,
            }}
          >
            <Typography sx={{ flex: 1, minWidth: 0, overflowWrap: "anywhere" }}>
              {index + 1}. {entry.name}
            </Typography>
            <MoveButtons name={entry.name} index={index} count={order.length} onMove={move} />
          </Box>
        ))}
      </Box>
    </ChangeDialog>
  );
}

export function CopyMenuDialog({
  api,
  sources,
  onClose,
}: {
  api: PartnerMenuApi;
  /** The caller's other outlets of the same business. */
  sources: FoodOutletListItem[];
  onClose: CloseDialog;
}) {
  const [source, setSource] = useState("");
  const [confirmed, setConfirmed] = useState(false);
  const change = useFoodChange(() => api.copyFrom(source, confirmed));
  return (
    <ChangeDialog
      title="Copy a menu"
      submitLabel="Copy menu"
      change={change}
      creates
      submitDisabled={source === "" || !confirmed}
      onSubmit={(event) => {
        event.preventDefault();
        change.mutate(undefined, { onSuccess: () => onClose("The menu was copied as a draft.") });
      }}
      onClose={onClose}
    >
      <Typography>
        Categories, dishes, sizes, add-ons, prices and pictures are copied. The copy is a draft of
        its own: later changes of one menu do not change the other. Everything in it starts as
        available.
      </Typography>
      <TextField
        select
        required
        label="Copy from"
        value={source}
        onChange={(event) => setSource(event.target.value)}
        helperText={sources.length === 0 ? "You have no other outlet in this business." : undefined}
      >
        {sources.map(({ id, name, city }) => (
          <MuiMenuItem key={id} value={id}>
            {name}, {city}
          </MuiMenuItem>
        ))}
      </TextField>
      <VegetarianConfirmation
        label="At this outlet, too, all copied dishes and add-ons contain no meat, fish or eggs."
        checked={confirmed}
        onChange={setConfirmed}
      />
    </ChangeDialog>
  );
}

export function ItemImageDialog({
  api,
  item,
  onClose,
}: {
  api: PartnerMenuApi;
  item: MenuItem;
  onClose: CloseDialog;
}) {
  const [file, setFile] = useState<File | null>(null);
  const change = useFoodChange((chosen: File) => api.setImage(item, chosen));
  const problem = file ? validateImageFile(file) : null;
  return (
    <ChangeDialog
      title={`Picture of ${item.name}`}
      submitLabel="Upload picture"
      change={change}
      submitDisabled={!file || problem !== null}
      onSubmit={(event) => {
        event.preventDefault();
        if (file && !problem) {
          change.mutate(file, { onSuccess: () => onClose("The picture was saved.") });
        }
      }}
      onClose={onClose}
    >
      {item.imageUrl ? (
        <Alert severity="info" role="note">
          The new picture replaces the present one.
        </Alert>
      ) : null}
      <Box>
        <Typography component="label" htmlFor="dish-picture" sx={{ display: "block", mb: 1 }}>
          Picture (JPEG, PNG or WebP, up to 5 MB)
        </Typography>
        <Typography id="dish-picture-hint" color="text.secondary" variant="body2" sx={{ mb: 1 }}>
          At least 200 × 200 pixels. Place, camera and other hidden details are removed. Everything
          that can be seen in the picture stays.
        </Typography>
        <input
          id="dish-picture"
          type="file"
          accept={acceptedImageTypes.join(",")}
          disabled={change.isPending}
          aria-invalid={problem ? true : undefined}
          aria-describedby={problem ? "dish-picture-hint dish-picture-error" : "dish-picture-hint"}
          onChange={(event) => {
            change.reset();
            setFile(event.target.files?.[0] ?? null);
          }}
        />
        {problem ? (
          <Typography id="dish-picture-error" color="error" variant="body2" sx={{ mt: 1 }}>
            {problem}
          </Typography>
        ) : null}
      </Box>
    </ChangeDialog>
  );
}
