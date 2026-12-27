import { zodResolver } from "@hookform/resolvers/zod";
import DeleteOutlineIcon from "@mui/icons-material/DeleteOutlined";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import FormControlLabel from "@mui/material/FormControlLabel";
import FormLabel from "@mui/material/FormLabel";
import IconButton from "@mui/material/IconButton";
import MuiMenuItem from "@mui/material/MenuItem";
import Radio from "@mui/material/Radio";
import RadioGroup from "@mui/material/RadioGroup";
import Switch from "@mui/material/Switch";
import Typography from "@mui/material/Typography";
import { type ReactNode, useId, useState } from "react";
import {
  type Control,
  Controller,
  type FieldPath,
  useFieldArray,
  useForm,
  useFormState,
  useWatch,
} from "react-hook-form";

import { getFieldErrors } from "@/api/errors";
import { FormTextField } from "@/components/FormTextField";

import { bringIntoView } from "../bringIntoView";
import { ChangeDialog, type CloseDialog } from "../ChangeDialog";
import { useFoodChange } from "../hooks";
import { isOutcomeUnknown, isStale } from "../rules";
import type { PartnerMenuApi } from "./api";
import { MoveButtons } from "./MoveButtons";
import {
  itemSchema,
  type ItemValues,
  menuLimits,
  toFormPath,
  toItemInput,
  toItemValues,
} from "./rules";
import type { MenuCategory, MenuItem } from "./types";
import { VegetarianConfirmation } from "./VegetarianConfirmation";

type ItemControl = Control<ItemValues>;
const rupees = { htmlInput: { inputMode: "decimal" as const } };
const whole = { htmlInput: { inputMode: "numeric" as const } };
const newRow = { key: "", name: "", price: "" };

/** The whole dish with sizes and add-ons. It is saved in one step, so customers never see half of it. */
export function ItemDialog({
  api,
  item,
  categories,
  categoryId,
  onSaved,
  onClose,
}: {
  api: PartnerMenuApi;
  /** Undefined for a new one. */
  item?: MenuItem;
  categories: MenuCategory[];
  /** Chosen for a new dish. */
  categoryId: string;
  onSaved: (saved: MenuItem) => void;
  onClose: CloseDialog;
}) {
  const change = useFoodChange((values: ItemValues) =>
    item ? api.updateItem(item, toItemInput(values)) : api.addItem(toItemInput(values)),
  );
  const form = useForm<ItemValues>({
    resolver: zodResolver(itemSchema),
    defaultValues: toItemValues(item, categoryId),
  });
  const { control } = form;
  const { isDirty } = useFormState({ control });
  const pricing = useWatch({ control, name: "pricing" });
  const [leaving, setLeaving] = useState(false);
  const nothingToKeep = isStale(change.error) || (!item && isOutcomeUnknown(change.error));

  return (
    <ChangeDialog
      title={item ? `Edit ${item.name}` : "New dish"}
      submitLabel={item ? "Save dish" : "Add dish"}
      change={change}
      creates={!item}
      onSubmit={form.handleSubmit((values) => {
        setLeaving(false);
        change.mutate(values, {
          onSuccess: onSaved,
          onError: (error) => {
            for (const [field, message] of Object.entries(getFieldErrors(error))) {
              const path = toFormPath(field) as FieldPath<ItemValues>;
              if (form.getValues(path) !== undefined) {
                form.setError(path, { type: "server", message });
              }
            }
          },
        });
      })}
      // A click beside this long form must not throw it away.
      onClose={() => (isDirty && !nothingToKeep ? setLeaving(true) : onClose())}
    >
      {leaving ? (
        <Alert
          ref={bringIntoView}
          severity="warning"
          action={
            <>
              <Button color="inherit" size="small" onClick={() => setLeaving(false)}>
                Keep editing
              </Button>
              <Button color="inherit" size="small" onClick={() => onClose()}>
                Discard
              </Button>
            </>
          }
        >
          Your changes are not saved.
        </Alert>
      ) : null}
      <FormTextField control={control} name="name" label="Name" required />
      <FormTextField control={control} name="categoryId" label="Category" select required>
        {categories.map(({ id, name }) => (
          <MuiMenuItem key={id} value={id}>
            {name}
          </MuiMenuItem>
        ))}
      </FormTextField>
      <FormTextField
        control={control}
        name="description"
        label="Description"
        multiline
        minRows={2}
        helperText="Optional."
      />
      <Controller
        control={control}
        name="isActive"
        render={({ field }) => (
          <FormControlLabel
            label="Active: this dish is offered"
            control={<Switch checked={field.value} onChange={field.onChange} />}
          />
        )}
      />

      <Controller
        control={control}
        name="pricing"
        render={({ field }) => (
          <Box>
            <FormLabel id="dish-pricing">Price</FormLabel>
            <RadioGroup
              row
              aria-labelledby="dish-pricing"
              value={field.value}
              onChange={field.onChange}
            >
              <FormControlLabel value="single" control={<Radio />} label="One price" />
              <FormControlLabel value="sizes" control={<Radio />} label="Sizes" />
            </RadioGroup>
          </Box>
        )}
      />
      {pricing === "single" ? (
        <FormTextField
          control={control}
          name="price"
          label="Price in ₹"
          required
          slotProps={rupees}
          helperText="Including applicable taxes."
        />
      ) : (
        <Sizes control={control} />
      )}
      <AddOnGroups control={control} />
      <Controller
        control={control}
        name="vegetarianConfirmed"
        render={({ field, fieldState }) => (
          <VegetarianConfirmation
            label="This dish and all its add-ons contain no meat, fish or eggs."
            checked={field.value}
            onChange={field.onChange}
            error={fieldState.error?.message}
            inputRef={field.ref}
          />
        )}
      />
    </ChangeDialog>
  );
}

function Rows({ children }: { children: ReactNode }) {
  return <Box sx={{ display: "grid", gap: 1.5 }}>{children}</Box>;
}

/** Name, price, order and removal of one size or add-on. */
function PriceRow({
  control,
  path,
  kind,
  position,
  count,
  priceLabel,
  onMove,
  onRemove,
}: {
  control: ItemControl;
  path: `variants.${number}` | `addOnGroups.${number}.addOns.${number}`;
  kind: string;
  position: number;
  count: number;
  priceLabel: string;
  onMove: (from: number, to: number) => void;
  onRemove: () => void;
}) {
  const label = `${kind} ${position + 1}`;
  return (
    <Box
      role="group"
      aria-label={label}
      sx={{ display: "flex", flexWrap: "wrap", gap: 1, alignItems: "flex-start" }}
    >
      <Box sx={{ flex: "2 1 140px" }}>
        <FormTextField
          control={control}
          name={`${path}.name`}
          label="Name"
          size="small"
          required
          fullWidth
        />
      </Box>
      <Box sx={{ flex: "1 1 100px" }}>
        <FormTextField
          control={control}
          name={`${path}.price`}
          label={priceLabel}
          size="small"
          required
          fullWidth
          slotProps={rupees}
        />
      </Box>
      <Box sx={{ whiteSpace: "nowrap" }}>
        <MoveButtons name={label} index={position} count={count} onMove={onMove} />
        <IconButton aria-label={`Remove ${label}`} onClick={onRemove}>
          <DeleteOutlineIcon fontSize="small" />
        </IconButton>
      </Box>
    </Box>
  );
}

function Sizes({ control }: { control: ItemControl }) {
  const { fields, append, move, remove } = useFieldArray({ control, name: "variants" });
  const { errors } = useFormState({ control, name: "variants" });
  const none = errors.variants?.root?.message ?? errors.variants?.message;
  return (
    <Rows>
      <Typography variant="body2" color="text.secondary">
        Each size has its own full price, including applicable taxes. Customers choose exactly one.
      </Typography>
      {fields.map((field, index) => (
        <PriceRow
          key={field.id}
          control={control}
          path={`variants.${index}`}
          kind="Size"
          position={index}
          count={fields.length}
          priceLabel="Price in ₹"
          onMove={move}
          onRemove={() => remove(index)}
        />
      ))}
      {none ? (
        <Typography color="error" variant="body2" role="alert">
          {none}
        </Typography>
      ) : null}
      <Box>
        <Button
          variant="outlined"
          size="small"
          disabled={fields.length >= menuLimits.variants}
          onClick={() => append(newRow)}
        >
          Add a size
        </Button>
      </Box>
    </Rows>
  );
}

function AddOnGroups({ control }: { control: ItemControl }) {
  const { fields, append, move, remove } = useFieldArray({ control, name: "addOnGroups" });
  return (
    <Rows>
      <Typography variant="h3">Add-ons</Typography>
      <Typography variant="body2" color="text.secondary">
        Groups of extras for this dish, for example breads or dips. Each add-on can be chosen once
        and costs the same for every size.
      </Typography>
      {fields.map((field, index) => (
        <AddOnGroup
          key={field.id}
          control={control}
          index={index}
          count={fields.length}
          onMove={move}
          onRemove={() => remove(index)}
        />
      ))}
      <Box>
        <Button
          variant="outlined"
          size="small"
          disabled={fields.length >= menuLimits.groups}
          onClick={() =>
            append({ key: "", name: "", minChoices: "0", maxChoices: "1", addOns: [newRow] })
          }
        >
          Add a group
        </Button>
      </Box>
    </Rows>
  );
}

function AddOnGroup({
  control,
  index,
  count,
  onMove,
  onRemove,
}: {
  control: ItemControl;
  index: number;
  count: number;
  onMove: (from: number, to: number) => void;
  onRemove: () => void;
}) {
  const titleId = useId();
  const path = `addOnGroups.${index}` as const;
  const { fields, append, move, remove } = useFieldArray({ control, name: `${path}.addOns` });
  const { errors } = useFormState({ control, name: path });
  const none = errors.addOnGroups?.[index]?.addOns;
  const title = `Group ${index + 1}`;
  return (
    <Box
      role="group"
      aria-labelledby={titleId}
      sx={{ border: 1, borderColor: "divider", borderRadius: 2, p: 1.5, display: "grid", gap: 1.5 }}
    >
      <Box sx={{ display: "flex", alignItems: "center" }}>
        <Typography id={titleId} sx={{ flex: 1, fontWeight: 600 }}>
          {title}
        </Typography>
        <MoveButtons name={title} index={index} count={count} onMove={onMove} />
        <IconButton aria-label={`Remove ${title}`} onClick={onRemove}>
          <DeleteOutlineIcon fontSize="small" />
        </IconButton>
      </Box>
      <FormTextField
        control={control}
        name={`${path}.name`}
        label="Group name"
        size="small"
        required
      />
      <Box sx={{ display: "flex", flexWrap: "wrap", gap: 1 }}>
        <Box sx={{ flex: "1 1 160px" }}>
          <FormTextField
            control={control}
            name={`${path}.minChoices`}
            label="Least choices"
            size="small"
            required
            fullWidth
            slotProps={whole}
            helperText="0 means optional."
          />
        </Box>
        <Box sx={{ flex: "1 1 160px" }}>
          <FormTextField
            control={control}
            name={`${path}.maxChoices`}
            label="Most choices"
            size="small"
            required
            fullWidth
            slotProps={whole}
          />
        </Box>
      </Box>
      {fields.map((field, position) => (
        <PriceRow
          key={field.id}
          control={control}
          path={`${path}.addOns.${position}`}
          kind="Add-on"
          position={position}
          count={fields.length}
          priceLabel="Extra in ₹"
          onMove={move}
          onRemove={() => remove(position)}
        />
      ))}
      {none?.root?.message || none?.message ? (
        <Typography color="error" variant="body2" role="alert">
          {none.root?.message ?? none.message}
        </Typography>
      ) : null}
      <Box>
        <Button
          variant="text"
          size="small"
          disabled={fields.length >= menuLimits.addOns}
          onClick={() => append(newRow)}
        >
          Add an add-on
        </Button>
      </Box>
    </Box>
  );
}
