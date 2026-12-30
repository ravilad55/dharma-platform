import React, { useState } from "react";
import { ActivityIndicator, FlatList, Keyboard, KeyboardAvoidingView, Platform, Pressable, RefreshControl, ScrollView, StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";

import { Chip, colors, DharmaSearchBar, EmptyState, ErrorState, LineIcon, spacing, typography } from "../../../src/design-system";
import { FoodCartBar } from "../../../src/features/food/FoodCartBar";
import { FilterSheet } from "../../../src/features/food/FilterSheet";
import { NotUpToDate } from "../../../src/features/food/FoodParts";
import { MarketplaceSwitch } from "../../../src/features/food/MarketplaceSwitch";
import { OutletCard, OutletCardSkeletons } from "../../../src/features/food/OutletCard";
import { PinSheet } from "../../../src/features/food/PinSheet";
import { useFoodPin } from "../../../src/features/food/pinStore";
import { foodKeys, limitSearch, noFilters, problemOf, problemText, SEARCH_MIN, useFoodOutlets, useKeepFresh } from "../../../src/features/food/useFood";
import { MarketplaceHeader } from "../../../src/features/marketplace/MarketplaceHeader";
import { MarketplaceTabBar } from "../../../src/features/marketplace/MarketplaceTabBar";
import { useDebouncedValue } from "../../../src/hooks/useDebouncedValue";

const SEARCH_DELAY_MS = 400;

export default function FoodHomeScreen() {
  const place = useFoodPin();
  const { pin, ready } = place;
  const [search, setSearch] = useState("");
  const [filters, setFilters] = useState(noFilters);
  const [sheet, setSheet] = useState<"pin" | "filters" | null>(null);
  const [refreshing, setRefreshing] = useState(false);
  const settledSearch = useDebouncedValue(search, SEARCH_DELAY_MS);
  // Emptying the field counts at once.
  const { query, outlets, totalCount } = useFoodOutlets({ search: search.trim() ? settledSearch : "", filters, pin, enabled: ready });
  useKeepFresh(foodKeys.outlets);

  const searching = search.trim().length >= SEARCH_MIN;
  const deliversToPin = filters.deliversToPin && pin !== null;
  const filterCount = (filters.kind ? 1 : 0) + filters.services.length + (filters.openNow ? 1 : 0) + (deliversToPin ? 1 : 0);
  const problem = problemOf(query.error);
  const retry = () => void query.refetch();
  const loadMore = () => {
    if (query.hasNextPage && !query.isFetching && !query.isFetchNextPageError) void query.fetchNextPage();
  };
  const refresh = async () => {
    setRefreshing(true);
    await query.refetch();
    setRefreshing(false);
  };
  const openSheet = (next: "pin" | "filters") => {
    Keyboard.dismiss();
    setSheet(next);
  };

  const header = (
    <View style={styles.head}>
      <View style={styles.wide}>
        <MarketplaceHeader location={pin ? [pin, place.typed ? null : place.addressLabel].filter(Boolean).join(" · ") : "Add PIN code"} onLocationPress={() => openSheet("pin")} />
        <MarketplaceSwitch active="food" />
        <DharmaSearchBar value={search} onChangeText={(text) => setSearch(limitSearch(text))} placeholder="Search restaurants and kitchens" style={styles.search} />
        {search.trim() && !searching ? <Text style={styles.hint}>Type at least {SEARCH_MIN} characters.</Text> : null}
        <ScrollView horizontal showsHorizontalScrollIndicator={false} keyboardShouldPersistTaps="handled" contentContainerStyle={styles.chips}>
          <Chip testID="open-filters" label={filterCount ? `Filters (${filterCount})` : "Filters"} accessibilityLabel={filterCount ? `Filters, ${filterCount} active` : "Filters"} selected={filterCount > 0} onPress={() => openSheet("filters")} />
          <Chip testID="quick-open-now" label="Open now" selected={filters.openNow} onPress={() => setFilters({ ...filters, openNow: !filters.openNow })} />
          {pin ? <Chip testID="quick-delivers" label={`Delivers to ${pin}`} selected={deliversToPin} onPress={() => setFilters({ ...filters, deliversToPin: !filters.deliversToPin })} /> : null}
        </ScrollView>
      </View>
      {!pin && ready && filters.services.includes("delivery") ? (
        <Pressable testID="pin-prompt" accessibilityRole="button" accessibilityLabel="Add your PIN code to see who delivers to you" onPress={() => openSheet("pin")} style={styles.prompt}>
          <LineIcon name="pin" size={20} color={colors.primary} />
          <Text style={styles.promptText}>Add your PIN code to see who delivers to you</Text>
          <LineIcon name="chevron-right" size={16} color={colors.primary} />
        </Pressable>
      ) : null}
      <View>
        <Text style={styles.title} accessibilityRole="header">{searching ? "Search Results" : "Restaurants & Cloud Kitchens"}</Text>
        {query.data ? <Text style={styles.count} accessibilityLiveRegion="polite">{totalCount} {totalCount === 1 ? "place" : "places"}</Text> : null}
      </View>
      {query.isRefetchError && problem && problem !== "missing" ? <NotUpToDate message={problemText[problem]} onRetry={retry} /> : null}
    </View>
  );

  const nothing = query.isError ? (
    <ErrorState testID="outlets-error" title="Restaurants could not be loaded" message={problemText[problem && problem !== "missing" ? problem : "failed"]} onRetry={retry} />
  ) : !query.data ? (
    <OutletCardSkeletons />
  ) : searching ? (
    <EmptyState testID="outlets-empty" title="Nothing found" message={filterCount ? "No restaurant or kitchen matches your search and filters." : "No restaurant or kitchen matches your search."} actionLabel="Clear Search" onAction={() => setSearch("")} icon={<LineIcon name="search" color={colors.primary} />} />
  ) : deliversToPin ? (
    <EmptyState testID="outlets-empty" title={`No delivery to ${pin} yet`} message={filterCount > 1 ? "Nothing with these filters delivers there. You can still look at menus." : "You can still look at menus."} actionLabel="Show All" onAction={() => setFilters(noFilters)} icon={<LineIcon name="pin" color={colors.primary} />} />
  ) : filterCount ? (
    <EmptyState testID="outlets-empty" title="Nothing found" message="Nothing matches these filters." actionLabel="Clear Filters" onAction={() => setFilters(noFilters)} icon={<LineIcon name="filter" color={colors.primary} />} />
  ) : (
    <EmptyState testID="outlets-empty" title="Nothing here yet" message="Restaurants and kitchens will appear here soon." icon={<LineIcon name="bowl" color={colors.primary} />} />
  );

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right"]}>
      <KeyboardAvoidingView style={styles.fill} behavior={Platform.OS === "ios" ? "padding" : undefined}>
        <FlatList
          testID="outlet-list"
          style={styles.fill}
          contentContainerStyle={styles.content}
          data={outlets}
          keyExtractor={(outlet) => outlet.id}
          renderItem={({ item }) => <OutletCard outlet={item} pin={pin} />}
          ListHeaderComponent={header}
          ListEmptyComponent={nothing}
          ListFooterComponent={
            query.isFetchingNextPage ? (
              <ActivityIndicator color={colors.primary} style={styles.footer} accessibilityLabel="Loading more" />
            ) : query.isFetchNextPageError ? (
              <Pressable testID="more-again" accessibilityRole="button" accessibilityLabel="Load more again" onPress={() => void query.fetchNextPage()} style={styles.more}>
                <Text style={styles.moreText}>More could not be loaded. Try again</Text>
              </Pressable>
            ) : null
          }
          onEndReached={loadMore}
          onEndReachedThreshold={0.5}
          keyboardShouldPersistTaps="handled"
          keyboardDismissMode="on-drag"
          showsVerticalScrollIndicator={false}
          refreshControl={<RefreshControl refreshing={refreshing} onRefresh={() => void refresh()} colors={[colors.primary]} tintColor={colors.primary} />}
        />
      </KeyboardAvoidingView>
      <FoodCartBar />
      {/* Food belongs to the Home tab, so its tab leads back to the first screen of it. */}
      <MarketplaceTabBar activeTab="home" onActiveTabPress={() => router.dismissTo("/(protected)/home")} />
      {sheet === "pin" ? <PinSheet {...place} onClose={() => setSheet(null)} /> : null}
      {sheet === "filters" ? <FilterSheet filters={filters} pin={pin} resultCount={query.data ? totalCount : null} onChange={setFilters} onAddPin={() => setSheet("pin")} onClose={() => setSheet(null)} /> : null}
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  fill: { flex: 1 },
  content: { flexGrow: 1, gap: 12, paddingHorizontal: spacing.md, paddingBottom: spacing.lg },
  head: { gap: 12 },
  // These parts bring their own side margin, as on Home.
  wide: { marginHorizontal: -spacing.md },
  search: { marginBottom: 0 },
  hint: { ...typography.small, color: colors.textMuted, marginHorizontal: spacing.md, marginTop: spacing.xs },
  chips: { gap: spacing.sm, paddingHorizontal: spacing.md, paddingTop: 12 },
  prompt: { minHeight: 48, flexDirection: "row", alignItems: "center", gap: spacing.sm, paddingHorizontal: 12, borderRadius: 12, backgroundColor: colors.primaryLight },
  promptText: { ...typography.label, flex: 1, paddingVertical: spacing.sm, color: colors.primary },
  title: { ...typography.heading, color: colors.text },
  count: { ...typography.small, color: colors.textMuted, marginTop: 2 },
  footer: { paddingVertical: spacing.md },
  more: { minHeight: 48, alignItems: "center", justifyContent: "center" },
  moreText: { ...typography.buttonSmall, color: colors.primary },
});
