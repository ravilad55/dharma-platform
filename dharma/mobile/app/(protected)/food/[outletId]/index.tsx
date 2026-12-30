import React, { useCallback, useMemo, useRef, useState } from "react";
import { FlatList, RefreshControl, ScrollView, StyleSheet, Text, View, type ViewToken } from "react-native";
import { router, useLocalSearchParams } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";

import type { FoodCategory, FoodDish, FoodMenu } from "../../../../src/api/food";
import { borderRadius, Chip, colors, EmptyState, ErrorState, LineIcon, Skeleton, spacing, typography } from "../../../../src/design-system";
import { DishRow } from "../../../../src/features/food/DishRow";
import { FoodCartBar } from "../../../../src/features/food/FoodCartBar";
import { NotUpToDate, PartnerStatement } from "../../../../src/features/food/FoodParts";
import { dishRoute, paramText } from "../../../../src/features/food/foodRoutes";
import { OutletHead } from "../../../../src/features/food/OutletHead";
import { PinSheet } from "../../../../src/features/food/PinSheet";
import { useFoodPin } from "../../../../src/features/food/pinStore";
import { foodKeys, problemOf, problemText, useFoodOutlet, useKeepFresh } from "../../../../src/features/food/useFood";
import { ScreenHeader } from "../../../../src/features/marketplace/ScreenHeader";

const toList = () => router.dismissTo("/(protected)/food");
const goBack = () => (router.canGoBack() ? router.back() : router.replace("/(protected)/food"));

export default function FoodOutletScreen() {
  const outletId = paramText(useLocalSearchParams<{ outletId?: string | string[] }>().outletId);
  // Another outlet starts without anything of the one before.
  return <OutletView key={outletId} outletId={outletId} />;
}

type Row = { key: string } & ({ type: "chips" } | { type: "category"; category: FoodCategory } | { type: "dish"; dish: FoodDish; categoryId: string } | { type: "end" });

/** One flat list, so that a menu of 500 dishes stays fast. The chips are its first row and stay at the top. */
function menuRows(menu: FoodMenu | undefined): Row[] {
  if (!menu?.categories.length) return [];
  return [
    { key: "chips", type: "chips" },
    ...menu.categories.flatMap((category): Row[] => [
      { key: category.id, type: "category", category },
      ...category.items.map((dish): Row => ({ key: `${category.id}/${dish.id}`, type: "dish", dish, categoryId: category.id })),
    ]),
    { key: "end", type: "end" },
  ];
}

const categoryOf = (row: Row) => (row.type === "category" ? row.category.id : row.type === "dish" ? row.categoryId : undefined);

const CHIPS_HEIGHT = 60;
const viewability = { itemVisiblePercentThreshold: 60 };

function OutletView({ outletId }: { outletId: string }) {
  const place = useFoodPin();
  const { outlet, menu, serviceability } = useFoodOutlet(outletId, place.pin);
  useKeepFresh(foodKeys.outlet(outletId));
  const [changesPin, setChangesPin] = useState(false);
  const [refreshing, setRefreshing] = useState(false);
  const [categoryId, setCategoryId] = useState<string | null>(null);
  const list = useRef<FlatList<Row>>(null);
  const chips = useRef<ScrollView>(null);
  const chipPositions = useRef<Record<string, number>>({});
  /** After a tap on a chip, until the list has arrived there. The categories on the way do not count. */
  const target = useRef<{ id: string; index: number; tries: number } | null>(null);

  const rows = useMemo(() => menuRows(menu.data), [menu.data]);
  const answers = [outlet, menu, ...(serviceability.data ? [serviceability] : [])];
  const problems = answers.map((query) => problemOf(query.error));
  const missing = problems.includes("missing");
  const problem = problems.find((value): value is "busy" | "offline" | "failed" => value !== null && value !== "missing");
  const load = () => Promise.all([outlet.refetch(), menu.refetch(), ...(place.pin ? [serviceability.refetch()] : [])]);
  const refresh = async () => {
    setRefreshing(true);
    await load();
    setRefreshing(false);
  };

  const show = useCallback((id: string) => {
    setCategoryId(id);
    chips.current?.scrollTo({ x: Math.max(0, (chipPositions.current[id] ?? 0) - spacing.md), animated: true });
  }, []);
  const scrollTo = (index: number, animated: boolean) => list.current?.scrollToIndex({ index, viewOffset: CHIPS_HEIGHT, animated });
  const openCategory = (id: string) => {
    const index = rows.findIndex((row) => row.type === "category" && row.category.id === id);
    if (index < 0) return;
    target.current = { id, index, tries: 0 };
    show(id);
    scrollTo(index, true);
  };
  // The rows have different heights, so the list does not know a place that it has never drawn. It goes near it and tries again from there.
  const comeCloser = ({ index, averageItemLength }: { index: number; averageItemLength: number }) => {
    list.current?.scrollToOffset({ offset: index * averageItemLength, animated: false });
    if (!target.current || ++target.current.tries > 10) return;
    setTimeout(() => {
      if (target.current?.index === index) scrollTo(index, false);
    }, 60);
  };
  // Always the same function: a list refuses another one later.
  const followScroll = useCallback(({ viewableItems }: { viewableItems: ViewToken<Row>[] }) => {
    const id = target.current ? undefined : viewableItems.map(({ item }) => categoryOf(item)).find(Boolean);
    if (id) show(id);
  }, [show]);

  if (missing) {
    return (
      <Frame title="Food">
        <EmptyState testID="outlet-missing" title="Not available any more" message="This restaurant or kitchen is not available any more." icon={<LineIcon name="bowl" color={colors.primary} />} actionLabel="Back to the List" onAction={toList} style={styles.state} />
      </Frame>
    );
  }
  if (!outlet.data) {
    return <Frame title="Food">{outlet.isError ? <ErrorState testID="outlet-error" title="The restaurant could not be loaded" message={problemText[problem ?? "failed"]} onRetry={() => void load()} style={styles.state} /> : <LoadingOutlet />}</Frame>;
  }

  const currency = menu.data?.currency ?? "INR";
  const active = categoryId ?? menu.data?.categories[0]?.id;
  const renderRow = ({ item: row }: { item: Row }) => {
    if (row.type === "dish") return <DishRow dish={row.dish} currency={currency} loadedAt={menu.dataUpdatedAt} onPress={() => router.push(dishRoute(outletId, row.dish.id))} />;
    if (row.type === "end") return <View style={styles.end}><PartnerStatement /></View>;
    if (row.type === "category") {
      return (
        <View style={styles.category} testID={`category-${row.category.id}`}>
          <Text style={styles.categoryName} accessibilityRole="header">{row.category.name}</Text>
          {row.category.description ? <Text style={styles.categoryText}>{row.category.description}</Text> : null}
        </View>
      );
    }
    return (
      <View style={styles.chipBar}>
        <ScrollView ref={chips} horizontal showsHorizontalScrollIndicator={false} contentContainerStyle={styles.chips} testID="menu-categories">
          {menu.data?.categories.map(({ id, name }) => (
            <View key={id} onLayout={({ nativeEvent }) => { chipPositions.current[id] = nativeEvent.layout.x; }}>
              <Chip testID={`menu-chip-${id}`} label={name} accessibilityLabel={`${name}, go to this part of the menu`} selected={id === active} onPress={() => openCategory(id)} />
            </View>
          ))}
        </ScrollView>
      </View>
    );
  };

  return (
    <Frame title={outlet.data.name}>
      <FlatList
        ref={list}
        testID="outlet-scroll"
        style={styles.fill}
        data={rows}
        extraData={[active, menu.dataUpdatedAt]}
        keyExtractor={(row) => row.key}
        renderItem={renderRow}
        stickyHeaderIndices={rows.length ? [1] : undefined}
        // React Native turns clipping off for a sticky header. If that happens when the menu arrives, Android loses rows and crashes.
        removeClippedSubviews={false}
        ListHeaderComponent={
          <>
            {answers.some((query) => query.isRefetchError) && problem ? <View style={styles.stale}><NotUpToDate message={problemText[problem]} onRetry={() => void load()} /></View> : null}
            <OutletHead outlet={outlet.data} pin={place.pin} serviceability={serviceability.data} serviceabilityFailed={serviceability.isError} onRetryServiceability={() => void serviceability.refetch()} onChangePin={() => setChangesPin(true)} />
          </>
        }
        ListEmptyComponent={
          menu.data ? (
            <EmptyState testID="menu-empty" title="No dishes at the moment" message="Please come back later." />
          ) : menu.isError ? (
            <ErrorState testID="menu-error" title="The menu could not be loaded" message={problemText[problem ?? "failed"]} onRetry={() => void menu.refetch()} />
          ) : (
            <LoadingMenu />
          )
        }
        onScrollToIndexFailed={comeCloser}
        onScrollBeginDrag={() => { target.current = null; }}
        onMomentumScrollEnd={() => { target.current = null; }}
        onViewableItemsChanged={followScroll}
        viewabilityConfig={viewability}
        initialNumToRender={12}
        showsVerticalScrollIndicator={false}
        refreshControl={<RefreshControl refreshing={refreshing} onRefresh={() => void refresh()} colors={[colors.primary]} tintColor={colors.primary} />}
      />
      <FoodCartBar />
      {changesPin ? <PinSheet {...place} onClose={() => setChangesPin(false)} /> : null}
    </Frame>
  );
}

function Frame({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <SafeAreaView style={styles.safeArea}>
      <ScreenHeader title={title} onBack={goBack} />
      {children}
    </SafeAreaView>
  );
}

function LoadingOutlet() {
  return (
    <View testID="outlet-loading">
      <View style={styles.loading}>
        <Skeleton height={128} radius={borderRadius.lg} accessibilityLabel="Loading restaurant" />
        <Skeleton width="70%" height={28} />
        <Skeleton width="50%" height={16} />
        <Skeleton width="60%" height={16} />
      </View>
      <LoadingMenu />
    </View>
  );
}

function LoadingMenu() {
  return (
    <View testID="menu-loading" style={styles.loading}>
      {[0, 1, 2].map((index) => (
        <View key={index} style={styles.loadingRow}>
          <View style={styles.loadingTexts}>
            <Skeleton width="80%" height={18} />
            <Skeleton width="30%" height={18} />
            <Skeleton width="95%" height={14} />
          </View>
          <Skeleton width={104} height={104} radius={borderRadius.md} />
        </View>
      ))}
    </View>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  fill: { flex: 1 },
  state: { flex: 1 },
  stale: { paddingHorizontal: spacing.md, paddingBottom: spacing.md },
  chipBar: { minHeight: CHIPS_HEIGHT, justifyContent: "center", borderTopWidth: 1, borderBottomWidth: 1, borderColor: colors.border, backgroundColor: colors.white },
  chips: { gap: spacing.sm, paddingHorizontal: spacing.md, paddingVertical: 7 },
  category: { paddingHorizontal: spacing.md, paddingTop: spacing.lg, paddingBottom: spacing.xs },
  categoryName: { ...typography.heading, color: colors.text },
  categoryText: { ...typography.small, color: colors.textMuted, marginTop: 2 },
  end: { padding: spacing.md, paddingBottom: spacing.xl },
  loading: { gap: 14, padding: spacing.md },
  loadingRow: { flexDirection: "row", gap: spacing.md },
  loadingTexts: { flex: 1, gap: 10 },
});
