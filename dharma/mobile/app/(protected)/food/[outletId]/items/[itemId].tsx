import React, { useState } from "react";
import { Pressable, RefreshControl, ScrollView, StyleSheet, Text, useWindowDimensions, View } from "react-native";
import { router, useLocalSearchParams } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";

import type { FoodAddOnGroup, FoodDishDetails } from "../../../../../src/api/food";
import { borderRadius, colors, EmptyState, ErrorState, LineIcon, Skeleton, spacing, typography } from "../../../../../src/design-system";
import { currentChoices, type DishChoices, missingChoices, noChoices, previewPrice, toggleAddOn } from "../../../../../src/features/food/dishChoices";
import { AddToFoodCart } from "../../../../../src/features/food/AddToFoodCart";
import { FoodCartBar } from "../../../../../src/features/food/FoodCartBar";
import { FoodImage } from "../../../../../src/features/food/FoodImage";
import { NotUpToDate, PartnerStatement, SoldOutLabel, VegetarianMark } from "../../../../../src/features/food/FoodParts";
import { outletRoute, paramText } from "../../../../../src/features/food/foodRoutes";
import { addOnPriceText, dishPriceText, groupRuleText } from "../../../../../src/features/food/foodText";
import { foodKeys, problemOf, problemText, useFoodDish, useKeepFresh } from "../../../../../src/features/food/useFood";
import { ScreenHeader } from "../../../../../src/features/marketplace/ScreenHeader";
import { formatMinor } from "../../../../../src/utils/money";

export default function FoodDishScreen() {
  const params = useLocalSearchParams<{ outletId?: string | string[]; itemId?: string | string[] }>();
  const outletId = paramText(params.outletId);
  const itemId = paramText(params.itemId);
  // Another dish starts without the choices of the one before.
  return <DishView key={`${outletId}/${itemId}`} outletId={outletId} itemId={itemId} />;
}

function DishView({ outletId, itemId }: { outletId: string; itemId: string }) {
  const query = useFoodDish(outletId, itemId);
  useKeepFresh(foodKeys.dish(outletId, itemId));
  const [refreshing, setRefreshing] = useState(false);
  const [marked, setMarked] = useState<DishChoices>(noChoices);
  const problem = problemOf(query.error);
  const toOutlet = () => (router.canGoBack() ? router.back() : router.replace(outletRoute(outletId)));
  const refresh = async () => {
    setRefreshing(true);
    await query.refetch();
    setRefreshing(false);
  };

  return (
    <SafeAreaView style={styles.safeArea}>
      <ScreenHeader title="Dish" onBack={toOutlet} />
      {problem === "missing" ? (
        <EmptyState testID="dish-missing" title="Not on the menu any more" message="This dish is not available any more." icon={<LineIcon name="bowl" color={colors.primary} />} actionLabel="Back to the Menu" onAction={toOutlet} style={styles.fill} />
      ) : query.data ? (
        <>
          <ScrollView testID="dish-scroll" style={styles.fill} contentContainerStyle={styles.content} showsVerticalScrollIndicator={false} refreshControl={<RefreshControl refreshing={refreshing} onRefresh={() => void refresh()} colors={[colors.primary]} tintColor={colors.primary} />}>
            {query.isRefetchError && problem ? <NotUpToDate message={problemText[problem]} onRetry={() => void query.refetch()} /> : null}
            <Dish details={query.data} loadedAt={query.dataUpdatedAt} marked={marked} setMarked={setMarked} />
          </ScrollView>
          <FoodCartBar />
          {query.data.dish.isSoldOut ? null : <AddToFoodCart details={query.data} choices={currentChoices(query.data, marked)} />}
        </>
      ) : query.isError ? (
        <ErrorState testID="dish-error" title="The dish could not be loaded" message={problemText[problem ?? "failed"]} onRetry={() => void query.refetch()} style={styles.fill} />
      ) : (
        <LoadingDish />
      )}
    </SafeAreaView>
  );
}

type DishProps = { details: FoodDishDetails; loadedAt: number; marked: DishChoices; setMarked: (choices: DishChoices) => void };

function Dish({ details, loadedAt, marked, setMarked }: DishProps) {
  const { width } = useWindowDimensions();
  const { dish, addOnGroups, currency } = details;
  const choices = currentChoices(details, marked);
  const price = previewPrice(details, choices);
  const missing = missingChoices(details, choices);
  const imageWidth = Math.min(width - spacing.md * 2, 480);
  const hasChoices = dish.sizes.length > 0 || addOnGroups.length > 0;

  return (
    <>
      {/* The placeholder needs less room than a picture. */}
      <View style={[styles.image, { width: imageWidth, height: dish.imageUrl ? imageWidth * 0.75 : 140 }, dish.isSoldOut && styles.greyImage]}>
        <FoodImage imageUrl={dish.imageUrl} size="large" loadedAt={loadedAt} />
      </View>
      <View style={styles.block}>
        <VegetarianMark mark={dish.dietaryMark} withText />
        <Text style={styles.name} accessibilityRole="header">{dish.name}</Text>
        <Text testID="dish-price" style={[styles.price, dish.isSoldOut && styles.grey]}>{dishPriceText(dish, currency)}</Text>
        {dish.isSoldOut ? <SoldOutLabel /> : null}
        {dish.description?.trim() ? <Text style={styles.description}>{dish.description.trim()}</Text> : null}
      </View>

      {dish.sizes.length > 0 ? (
        <Section title="Sizes" rule="Full price for each size">
          {dish.sizes.map((size) => (
            <Option key={size.id} testID={`size-${size.id}`} single name={size.name} price={formatMinor(size.priceMinor, currency)} soldOut={size.isSoldOut} selected={choices.sizeId === size.id} onPress={() => setMarked({ ...choices, sizeId: choices.sizeId === size.id ? null : size.id })} />
          ))}
        </Section>
      ) : null}
      {addOnGroups.map((group) => <AddOnGroup key={group.id} group={group} currency={currency} chosen={choices.addOns[group.id] ?? []} onChange={(chosen) => setMarked({ ...choices, addOns: { ...choices.addOns, [group.id]: chosen } })} />)}

      {hasChoices && !dish.isSoldOut ? (
        <View style={styles.preview} testID="price-preview" accessibilityLiveRegion="polite">
          <View style={styles.previewRow}>
            <Text style={styles.previewLabel}>Price with your choices</Text>
            <Text style={styles.previewPrice} testID="preview-price">{price === null ? "–" : formatMinor(price, currency)}</Text>
          </View>
          {missing.map((text) => <Text key={text} style={styles.previewText}>{text}</Text>)}
          <Text style={styles.previewText}>For one. The cart shows the current price.</Text>
        </View>
      ) : null}
      <PartnerStatement />
    </>
  );
}

function AddOnGroup({ group, currency, chosen, onChange }: { group: FoodAddOnGroup; currency: string; chosen: string[]; onChange: (chosen: string[]) => void }) {
  const full = group.maxChoices > 1 && chosen.length >= group.maxChoices;
  return (
    <Section title={group.name} rule={groupRuleText(group)} testID={`group-${group.id}`}>
      {group.addOns.map((addOn) => {
        const selected = chosen.includes(addOn.id);
        return <Option key={addOn.id} testID={`addon-${addOn.id}`} single={group.maxChoices === 1} name={addOn.name} price={addOnPriceText(addOn.priceMinor, currency)} soldOut={addOn.isSoldOut} blocked={full && !selected} selected={selected} onPress={() => onChange(toggleAddOn(group, chosen, addOn.id))} />;
      })}
    </Section>
  );
}

function Section({ title, rule, testID, children }: { title: string; rule: string; testID?: string; children: React.ReactNode }) {
  return (
    <View testID={testID}>
      <Text style={styles.sectionTitle} accessibilityRole="header">{title}</Text>
      <Text style={styles.rule}>{rule}</Text>
      <View style={styles.options}>{children}</View>
    </View>
  );
}

type OptionProps = { name: string; price: string; soldOut: boolean; selected: boolean; single: boolean; blocked?: boolean; onPress: () => void; testID: string };

function Option({ name, price, soldOut, selected, single, blocked = false, onPress, testID }: OptionProps) {
  const disabled = soldOut || blocked;
  return (
    <Pressable
      testID={testID}
      accessibilityRole={single ? "radio" : "checkbox"}
      accessibilityLabel={[name, price, soldOut ? "sold out" : null].filter(Boolean).join(", ")}
      accessibilityState={{ checked: selected, disabled }}
      aria-checked={selected}
      disabled={disabled}
      onPress={onPress}
      style={({ pressed }) => [styles.option, pressed && styles.pressed]}
    >
      <View style={[styles.mark, single && styles.round, selected && styles.marked, disabled && styles.markDisabled]}>{selected ? <LineIcon name="check" size={14} color={colors.white} /> : null}</View>
      <View style={styles.optionTexts}>
        <Text style={[styles.optionName, disabled && styles.grey]}>{name}</Text>
        {soldOut ? <SoldOutLabel /> : null}
      </View>
      <Text style={[styles.optionPrice, disabled && styles.grey]}>{price}</Text>
    </Pressable>
  );
}

function LoadingDish() {
  return (
    <View testID="dish-loading" style={styles.content}>
      <Skeleton height={220} radius={borderRadius.lg} accessibilityLabel="Loading dish" />
      <Skeleton width="70%" height={28} />
      <Skeleton width="30%" height={24} />
      <Skeleton width="95%" height={16} />
      <Skeleton height={120} />
    </View>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  fill: { flex: 1 },
  content: { gap: spacing.lg, paddingHorizontal: spacing.md, paddingBottom: spacing.xl },
  image: { alignSelf: "center", borderRadius: borderRadius.lg, overflow: "hidden" },
  greyImage: { opacity: 0.45 },
  block: { gap: spacing.sm },
  name: { ...typography.display, color: colors.text },
  price: { ...typography.priceLarge, color: colors.primary },
  grey: { color: colors.textMuted },
  description: { ...typography.body, color: colors.text },
  sectionTitle: { ...typography.heading, color: colors.text },
  rule: { ...typography.small, color: colors.textMuted, marginTop: 2 },
  options: { marginTop: spacing.sm, borderWidth: 1, borderColor: colors.border, borderRadius: borderRadius.md, overflow: "hidden" },
  option: { minHeight: 52, flexDirection: "row", alignItems: "center", gap: 12, paddingHorizontal: 12, paddingVertical: spacing.sm, backgroundColor: colors.white },
  pressed: { backgroundColor: colors.warmCreamLight },
  mark: { width: 22, height: 22, alignItems: "center", justifyContent: "center", borderWidth: 1.5, borderColor: colors.controlBorder, borderRadius: borderRadius.xs },
  round: { borderRadius: 11 },
  marked: { borderColor: colors.primary, backgroundColor: colors.primary },
  markDisabled: { borderColor: colors.border, backgroundColor: colors.warmCreamLight },
  optionTexts: { flex: 1, gap: 2 },
  optionName: { ...typography.body, color: colors.text },
  optionPrice: { ...typography.label, color: colors.text },
  preview: { gap: spacing.xs, padding: spacing.md, borderRadius: borderRadius.md, backgroundColor: colors.primaryLight },
  previewRow: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: spacing.md },
  previewLabel: { ...typography.bodyStrong, flex: 1, color: colors.text },
  previewPrice: { ...typography.priceTotal, color: colors.primary },
  previewText: { ...typography.small, color: colors.textOnSoft },
});
