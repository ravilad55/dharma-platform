import React, { useState } from "react";
import { ActivityIndicator, FlatList, RefreshControl, StyleSheet, View } from "react-native";
import { router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";

import { colors, EmptyState, ErrorState, LineIcon, Skeleton, spacing } from "../../../../src/design-system";
import { NotUpToDate } from "../../../../src/features/food/FoodParts";
import { OrdersSwitch } from "../../../../src/features/food/MarketplaceSwitch";
import { FoodOrderCard } from "../../../../src/features/food/order/FoodOrderCard";
import { TextLink } from "../../../../src/features/food/order/OrderParts";
import { foodOrderKeys, useFoodOrderList } from "../../../../src/features/food/order/useFoodOrders";
import { problemOf, problemText, useKeepFresh } from "../../../../src/features/food/useFood";
import { MarketplaceTabBar } from "../../../../src/features/marketplace/MarketplaceTabBar";
import { TabHeader } from "../../../../src/features/marketplace/TabHeader";

/** The food orders, in the tab Orders. Those of Pooja Samagri are orders/index.tsx. */
export default function FoodOrdersScreen() {
  const { query, orders } = useFoodOrderList();
  useKeepFresh(foodOrderKeys.list);
  const [refreshing, setRefreshing] = useState(false);
  const problem = problemOf(query.error);
  const message = problemText[problem && problem !== "missing" ? problem : "failed"];
  const refresh = async () => {
    setRefreshing(true);
    await query.refetch();
    setRefreshing(false);
  };

  const content = () => {
    if (!query.data) {
      if (query.isError) return <ErrorState testID="food-orders-error" title="Your food orders could not be loaded" message={message} onRetry={() => void query.refetch()} style={styles.fill} />;
      return (
        <View testID="food-orders-loading" style={styles.list}>
          <Skeleton height={150} accessibilityLabel="Loading your food orders" />
          <Skeleton height={150} />
        </View>
      );
    }
    if (orders.length === 0) {
      return <EmptyState testID="food-orders-empty" title="No food orders yet" message="Your food orders will appear here as soon as you have placed one." icon={<LineIcon name="bowl" size={28} color={colors.primary} />} actionLabel="Find Food" onAction={() => router.dismissTo("/(protected)/food")} style={styles.fill} />;
    }
    return (
      <FlatList
        testID="food-orders"
        data={orders}
        keyExtractor={(order) => order.id}
        renderItem={({ item }) => <FoodOrderCard order={item} />}
        contentContainerStyle={styles.list}
        showsVerticalScrollIndicator={false}
        ListHeaderComponent={query.isRefetchError ? <NotUpToDate message={message} onRetry={() => void query.refetch()} /> : null}
        ListFooterComponent={
          query.isFetchingNextPage ? <ActivityIndicator color={colors.primary} accessibilityLabel="Loading more food orders" />
            : query.isFetchNextPageError ? <TextLink testID="food-orders-more-again" title="More could not be loaded. Try again" onPress={() => void query.fetchNextPage()} /> : null
        }
        onEndReached={() => {
          if (query.hasNextPage && !query.isFetching && !query.isFetchNextPageError) void query.fetchNextPage();
        }}
        onEndReachedThreshold={0.5}
        refreshControl={<RefreshControl refreshing={refreshing} onRefresh={() => void refresh()} colors={[colors.primary]} tintColor={colors.primary} />}
      />
    );
  };

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right"]}>
      <TabHeader title="My Orders" />
      <OrdersSwitch active="food" />
      <View style={styles.fill}>{content()}</View>
      <MarketplaceTabBar activeTab="orders" onActiveTabPress={() => router.dismissTo("/(protected)/orders")} />
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  fill: { flex: 1 },
  list: { gap: 12, paddingHorizontal: spacing.md, paddingTop: spacing.xs, paddingBottom: spacing.lg },
});
