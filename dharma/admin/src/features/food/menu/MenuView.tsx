import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import Chip from "@mui/material/Chip";
import List from "@mui/material/List";
import ListItem from "@mui/material/ListItem";
import ListItemButton from "@mui/material/ListItemButton";
import ListItemText from "@mui/material/ListItemText";
import Typography from "@mui/material/Typography";
import type { ReactNode } from "react";

import { ActionMenu } from "@/components/ActionMenu";
import { EmptyState } from "@/components/StateViews";
import { ProductImage } from "@/features/catalog/ProductImage";
import { formatDate } from "@/features/shops/format";

import { Facts, Section } from "../Section";
import { formatPaise } from "./money";
import { hasDishToPublish, menuLimits, obstacleOf } from "./rules";
import type { FoodMenu, MenuAddOnGroup, MenuCategory, MenuItem, MenuVariant } from "./types";

/** What the user wants to do with a part of the menu. The page opens the dialog for it. */
export type MenuAction =
  | { kind: "add-category" }
  | { kind: "order-categories" }
  | { kind: "edit-category" | "delete-category" | "order-items"; category: MenuCategory }
  | { kind: "add-item"; categoryId: string }
  | {
      kind: "edit-item" | "delete-item" | "image" | "remove-image" | "availability";
      item: MenuItem;
    };

interface Permissions {
  mayManage: boolean;
  /** Sold out and available again. */
  maySetAvailability: boolean;
}

/** A whole menu, one category at a time. Without permissions it is only looked at. */
export function MenuView({
  menu,
  selectedId,
  onSelect,
  mayManage = false,
  maySetAvailability = false,
  onAction = () => undefined,
}: {
  menu: FoodMenu;
  /** An unknown one, for example a deleted one, stands for the first category. */
  selectedId: string | null;
  onSelect: (categoryId: string) => void;
  onAction?: (action: MenuAction) => void;
} & Partial<Permissions>) {
  const { categories, items } = menu;
  const selected = categories.find(({ id }) => id === selectedId) ?? categories[0];
  const inCategory = (id: string) => items.filter(({ categoryId }) => categoryId === id);
  const unavailable = items.filter((item) => item.isActive && !item.isOrderable).length;

  return (
    <>
      <Section title="Overview">
        <Box sx={{ mb: 2 }}>
          <Chip
            size="small"
            variant="outlined"
            color={menu.status === "published" ? "success" : "warning"}
            label={menu.status === "published" ? "Published" : "Draft"}
          />
        </Box>
        {menu.status === "draft" ? (
          <Alert severity="info" role="note" sx={{ mb: 2 }}>
            This menu is a draft and not visible to customers.
            {hasDishToPublish(menu)
              ? null
              : " Before it can be published, it needs an active dish in an active category."}
          </Alert>
        ) : mayManage ? (
          <Alert severity="info" role="note" sx={{ mb: 2 }}>
            This menu is published: every change counts as soon as it is saved.
          </Alert>
        ) : null}
        <Facts
          items={[
            ["Categories", categories.length],
            ["Dishes", items.length],
            ["Active, but cannot be ordered now", unavailable],
          ]}
        />
        <Typography color="text.secondary" sx={{ mt: 1 }}>
          All prices include applicable taxes.
        </Typography>
      </Section>

      <Box
        sx={{
          display: "grid",
          gap: 2,
          alignItems: "start",
          gridTemplateColumns: { xs: "minmax(0, 1fr)", md: "260px minmax(0, 1fr)" },
        }}
      >
        <Card component="nav" aria-label="Menu categories" sx={{ p: 1 }}>
          {categories.length > 0 ? (
            <List dense disablePadding>
              {categories.map((category) => (
                <ListItem key={category.id} disablePadding>
                  <ListItemButton
                    selected={category === selected}
                    aria-current={category === selected ? "true" : undefined}
                    onClick={() => onSelect(category.id)}
                  >
                    <ListItemText
                      primary={category.name}
                      secondary={`${dishes(inCategory(category.id).length)}${category.isActive ? "" : ", inactive"}`}
                      sx={{ overflowWrap: "anywhere" }}
                    />
                  </ListItemButton>
                </ListItem>
              ))}
            </List>
          ) : (
            <Typography color="text.secondary" sx={{ p: 1 }}>
              No categories yet.
            </Typography>
          )}
          {mayManage ? (
            <Box sx={{ display: "grid", gap: 1, p: 1 }}>
              <Button
                size="small"
                variant="outlined"
                disabled={categories.length >= menuLimits.categories}
                onClick={() => onAction({ kind: "add-category" })}
              >
                New category
              </Button>
              {categories.length > 1 ? (
                <Button size="small" onClick={() => onAction({ kind: "order-categories" })}>
                  Order categories
                </Button>
              ) : null}
            </Box>
          ) : null}
        </Card>
        {selected ? (
          <Category
            category={selected}
            items={inCategory(selected.id)}
            full={items.length >= menuLimits.items}
            mayManage={mayManage}
            maySetAvailability={maySetAvailability}
            onAction={onAction}
          />
        ) : (
          <Card>
            <EmptyState
              title="This menu is empty"
              message={
                mayManage ? "Start with a category, for example Starters." : "It has no dishes yet."
              }
            />
          </Card>
        )}
      </Box>
    </>
  );
}

const dishes = (count: number) => (count === 1 ? "1 dish" : `${count} dishes`);

function Category({
  category,
  items,
  full,
  mayManage,
  maySetAvailability,
  onAction,
}: {
  category: MenuCategory;
  items: MenuItem[];
  /** The menu has as many dishes as it can have. */
  full: boolean;
  onAction: (action: MenuAction) => void;
} & Permissions) {
  return (
    <Section
      title={category.name}
      actions={
        mayManage ? (
          <>
            <Button
              size="small"
              variant="contained"
              disabled={full}
              onClick={() => onAction({ kind: "add-item", categoryId: category.id })}
            >
              New dish
            </Button>
            <ActionMenu
              label={`Actions for category ${category.name}`}
              items={[
                {
                  label: "Edit category",
                  onSelect: () => onAction({ kind: "edit-category", category }),
                },
                ...(items.length > 1
                  ? [
                      {
                        label: "Order dishes",
                        onSelect: () => onAction({ kind: "order-items" as const, category }),
                      },
                    ]
                  : []),
                {
                  label: "Delete category",
                  danger: true,
                  onSelect: () => onAction({ kind: "delete-category", category }),
                },
              ]}
            />
          </>
        ) : null
      }
    >
      {category.isActive ? null : (
        <Alert severity="warning" role="note" sx={{ mb: 2 }}>
          This category is inactive: customers see none of its dishes.
        </Alert>
      )}
      {category.description ? (
        <Typography sx={{ mb: 2, overflowWrap: "anywhere" }}>{category.description}</Typography>
      ) : null}
      {items.length === 0 ? (
        <EmptyState title="No dishes in this category" />
      ) : (
        <Box component="ul" aria-label={`Dishes in ${category.name}`} sx={{ m: 0, p: 0 }}>
          {items.map((item) => (
            <Dish
              key={item.id}
              item={item}
              mayManage={mayManage}
              maySetAvailability={maySetAvailability}
              onAction={onAction}
            />
          ))}
        </Box>
      )}
    </Section>
  );
}

function Dish({
  item,
  mayManage,
  maySetAvailability,
  onAction,
}: { item: MenuItem; onAction: (action: MenuAction) => void } & Permissions) {
  const obstacle = obstacleOf(item);
  return (
    <Box
      component="li"
      sx={{
        listStyle: "none",
        display: "flex",
        flexWrap: "wrap",
        gap: 2,
        py: 2,
        borderTop: 1,
        borderColor: "divider",
      }}
    >
      {item.imageUrl ? (
        <Box sx={{ flex: "0 0 120px" }}>
          <ProductImage imageUrl={item.imageUrl} alt={item.name} variant="preview" />
        </Box>
      ) : null}
      <Box sx={{ flex: "1 1 240px", minWidth: 0, overflowWrap: "anywhere" }}>
        <Typography variant="h3">{item.name}</Typography>
        <Box sx={{ display: "flex", flexWrap: "wrap", gap: 1, my: 0.5 }}>
          <Chip size="small" variant="outlined" color="success" label="Vegetarian" />
          {obstacle ? (
            <Chip
              size="small"
              variant="outlined"
              color={item.isActive ? "warning" : "default"}
              label={obstacle}
              sx={{ height: "auto", "& .MuiChip-label": { whiteSpace: "normal" } }}
            />
          ) : null}
        </Box>
        {item.description ? <Typography>{item.description}</Typography> : null}
        {item.priceMinor !== null ? (
          <Typography sx={{ fontWeight: 600 }}>{formatPaise(item.priceMinor)}</Typography>
        ) : (
          <Prices label={`Sizes of ${item.name}`} entries={item.variants} />
        )}
        {item.addOnGroups.map((group) => (
          <Box key={group.id} sx={{ mt: 1 }}>
            <Typography variant="body2" sx={{ fontWeight: 600 }}>
              {group.name} ({choicesOf(group)})
            </Typography>
            <Prices label={group.name} entries={group.addOns} extra />
          </Box>
        ))}
        <Typography variant="body2" color="text.secondary" sx={{ mt: 1 }}>
          Confirmed as vegetarian by the partner on {formatDate(item.vegetarianConfirmedAt)}
        </Typography>
      </Box>
      {mayManage || maySetAvailability ? (
        <Box sx={{ display: "flex", gap: 1, alignItems: "flex-start", flexWrap: "wrap" }}>
          {maySetAvailability ? (
            <Button
              size="small"
              variant="outlined"
              aria-label={`Availability of ${item.name}`}
              onClick={() => onAction({ kind: "availability", item })}
            >
              Availability
            </Button>
          ) : null}
          {mayManage ? (
            <>
              <Button
                size="small"
                aria-label={`Edit ${item.name}`}
                onClick={() => onAction({ kind: "edit-item", item })}
              >
                Edit
              </Button>
              <ActionMenu
                label={`More actions for ${item.name}`}
                items={[
                  {
                    label: item.imageUrl ? "Replace picture" : "Add picture",
                    onSelect: () => onAction({ kind: "image", item }),
                  },
                  ...(item.imageUrl
                    ? [
                        {
                          label: "Remove picture",
                          danger: true,
                          onSelect: () => onAction({ kind: "remove-image" as const, item }),
                        },
                      ]
                    : []),
                  {
                    label: "Delete dish",
                    danger: true,
                    onSelect: () => onAction({ kind: "delete-item", item }),
                  },
                ]}
              />
            </>
          ) : null}
        </Box>
      ) : null}
    </Box>
  );
}

/** "optional, up to 3", "choose 1" or "choose 1 to 3". */
function choicesOf({ minChoices, maxChoices }: MenuAddOnGroup): string {
  if (minChoices === 0) return `optional, up to ${maxChoices}`;
  return minChoices === maxChoices
    ? `choose ${minChoices}`
    : `choose ${minChoices} to ${maxChoices}`;
}

function Prices({
  label,
  entries,
  extra = false,
}: {
  label: string;
  entries: MenuVariant[];
  /** On top of the price of the dish. */
  extra?: boolean;
}): ReactNode {
  return (
    <Box component="ul" aria-label={label} sx={{ m: 0, pl: 2.5 }}>
      {entries.map((entry) => (
        <li key={entry.id}>
          {entry.name}: {extra ? "+" : ""}
          {formatPaise(entry.priceMinor)}
          {entry.isSoldOut ? " (sold out)" : ""}
        </li>
      ))}
    </Box>
  );
}
