import React from "react";
import { StyleSheet, Text, View } from "react-native";

import type { FoodKind, FoodService } from "../../api/food";
import { Chip, colors, DharmaButton, spacing, typography } from "../../design-system";
import { BottomSheet } from "./BottomSheet";
import { type FoodFilters, noFilters } from "./useFood";

const kinds: { value: FoodKind | null; label: string }[] = [
  { value: null, label: "All" },
  { value: "restaurant", label: "Restaurants" },
  { value: "cloud_kitchen", label: "Cloud kitchens" },
];
const services: { value: FoodService; label: string }[] = [
  { value: "delivery", label: "Delivery" },
  { value: "takeaway", label: "Takeaway" },
  { value: "dine_in", label: "Dine-in" },
];

type FilterSheetProps = {
  filters: FoodFilters;
  pin: string | null;
  /** Null while the list for these filters is being loaded. */
  resultCount: number | null;
  onChange: (filters: FoodFilters) => void;
  onAddPin: () => void;
  onClose: () => void;
};

/** Every tap counts at once: the list behind the sheet and the number on its button follow. */
export function FilterSheet({ filters, pin, resultCount, onChange, onAddPin, onClose }: FilterSheetProps) {
  const toggleService = (service: FoodService) =>
    onChange({ ...filters, services: filters.services.includes(service) ? filters.services.filter((other) => other !== service) : [...filters.services, service] });
  return (
    <BottomSheet
      title="Filters"
      testID="filter-sheet"
      onClose={onClose}
      footer={
        <>
          <DharmaButton testID="filters-show" title={resultCount === null ? "Show Results" : `Show ${resultCount} ${resultCount === 1 ? "Result" : "Results"}`} onPress={onClose} />
          <DharmaButton testID="filters-clear" title="Clear Filters" variant="text" size="medium" onPress={() => onChange(noFilters)} />
        </>
      }
    >
      <Group title="Kind">
        {kinds.map(({ value, label }) => <Chip key={label} testID={`filter-kind-${value ?? "all"}`} label={label} selected={filters.kind === value} onPress={() => onChange({ ...filters, kind: value })} />)}
      </Group>
      <Group title="Offers at least one of">
        {services.map(({ value, label }) => <Chip key={value} testID={`filter-service-${value}`} label={label} selected={filters.services.includes(value)} onPress={() => toggleService(value)} />)}
      </Group>
      <Group title="Opening hours">
        <Chip testID="filter-open-now" label="Open now" selected={filters.openNow} onPress={() => onChange({ ...filters, openNow: !filters.openNow })} />
      </Group>
      <Group title="Delivery area">
        {pin ? (
          <Chip testID="filter-delivers" label={`Delivers to ${pin}`} selected={filters.deliversToPin} onPress={() => onChange({ ...filters, deliversToPin: !filters.deliversToPin })} />
        ) : (
          <DharmaButton testID="filter-add-pin" title="Add PIN Code" variant="secondary" size="medium" style={styles.addPin} onPress={onAddPin} />
        )}
      </Group>
    </BottomSheet>
  );
}

function Group({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <View>
      <Text style={styles.title}>{title}</Text>
      <View style={styles.chips}>{children}</View>
    </View>
  );
}

const styles = StyleSheet.create({
  title: { ...typography.label, color: colors.text, marginBottom: spacing.sm },
  chips: { flexDirection: "row", flexWrap: "wrap", alignContent: "flex-start", gap: spacing.sm },
  addPin: { width: "auto" },
});
