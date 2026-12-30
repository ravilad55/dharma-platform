import React, { useState } from "react";
import { ActivityIndicator, FlatList, Pressable, RefreshControl, StyleSheet, Text, View } from "react-native";
import { Redirect, router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";

import { getErrorMessage } from "../../../src/api/errors";
import { useAuthStore } from "../../../src/auth/store";
import { borderRadius, colors, EmptyState, ErrorState, LineIcon, Skeleton, spacing, typography } from "../../../src/design-system";
import { isFoodEnabled } from "../../../src/features/food/foodEnabled";
import { OrdersSwitch } from "../../../src/features/food/MarketplaceSwitch";
import { MarketplaceTabBar } from "../../../src/features/marketplace/MarketplaceTabBar";
import { TabHeader } from "../../../src/features/marketplace/TabHeader";
import { OrderCard } from "../../../src/features/orders/OrderCard";
import { OrderStatusFilter } from "../../../src/features/orders/OrderStatusFilter";
import { getOrderStatusPresentation } from "../../../src/features/orders/orderStatus";
import { useOrders } from "../../../src/features/orders/useOrders";

/** Pagination helper lives in a route-free module for testability. */
export { getNextOrdersPageParam } from "../../../src/features/orders/orderPagination";

export default function OrdersScreen() {
  const signedOut = useAuthStore((state) => state.status === "unauthenticated");
  const [status, setStatus] = useState<number | null>(null);
  const { query, orders, searching } = useOrders(status);

  if (signedOut) return <Redirect href="/(public)/login" />;

  const totalCount = query.data?.pages[0]?.totalCount ?? 0;

  const renderFooter = () => {
    if (query.isError) {
      return (
        <View style={styles.footer} testID="orders-more-error" accessibilityRole="alert">
          <Text style={styles.footerText}>Not all orders could be loaded.</Text>
          <Pressable accessibilityRole="button" accessibilityLabel="Try Again" onPress={() => void (query.isFetchNextPageError ? query.fetchNextPage() : query.refetch())} style={styles.retry}>
            <Text style={styles.retryText}>Try Again</Text>
          </Pressable>
        </View>
      );
    }
    if (query.isFetchingNextPage || searching) {
      return (
        <View testID="orders-loading-more" style={styles.footer}>
          <ActivityIndicator color={colors.primary} accessibilityLabel="Loading more orders" />
        </View>
      );
    }
    return null;
  };

  const renderContent = () => {
    if (query.isPending) return <OrdersSkeleton />;
    if (query.isError && !query.data) {
      return (
        <View style={styles.centred}>
          <ErrorState testID="orders-error" title="Unable to load your orders" message={getErrorMessage(query.error, "Your orders could not be loaded.")} onRetry={() => void query.refetch()} />
        </View>
      );
    }
    if (totalCount === 0) {
      return (
        <View style={styles.centred}>
          <EmptyState
            testID="orders-empty"
            title="No orders yet"
            message="Your orders will appear here as soon as you have placed one."
            actionLabel="Explore Pooja Samagri"
            onAction={() => router.replace("/(protected)/samagri")}
            icon={<LineIcon name="orders" size={28} color={colors.primary} />}
          />
        </View>
      );
    }
    return (
      <>
        <OrderStatusFilter selected={status} onSelect={setStatus} />
        <FlatList
          // Another filter starts at the top.
          key={status ?? "all"}
          testID="orders-list"
          data={orders}
          keyExtractor={(order) => order.id}
          renderItem={({ item }) => <OrderCard order={item} onPress={() => router.push(`/(protected)/orders/${item.id}`)} />}
          contentContainerStyle={styles.list}
          showsVerticalScrollIndicator={false}
          onEndReached={() => {
            if (query.hasNextPage && !query.isFetching && !query.isError) void query.fetchNextPage();
          }}
          onEndReachedThreshold={0.5}
          refreshControl={<RefreshControl refreshing={query.isRefetching && !query.isFetchingNextPage} onRefresh={() => void query.refetch()} colors={[colors.primary]} tintColor={colors.primary} />}
          ListEmptyComponent={
            searching || query.isError || status === null ? null : (
              <EmptyState testID="orders-filter-empty" title={`No ${getOrderStatusPresentation(status).label} orders`} message="None of your orders has this status right now." actionLabel="Show All Orders" onAction={() => setStatus(null)} />
            )
          }
          ListFooterComponent={renderFooter()}
        />
      </>
    );
  };

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right"]}>
      <TabHeader title="My Orders" />
      {isFoodEnabled() ? <OrdersSwitch active="samagri" /> : null}
      <View style={styles.content}>{renderContent()}</View>
      <MarketplaceTabBar activeTab="orders" />
    </SafeAreaView>
  );
}

function OrdersSkeleton() {
  return (
    <View testID="orders-loading" accessibilityLabel="Loading your orders" style={styles.list}>
      {[0, 1, 2].map((index) => (
        <View key={index} style={styles.skeletonCard}>
          <View style={styles.skeletonRow}>
            <Skeleton width="50%" height={18} accessibilityLabel="Loading order number" />
            <Skeleton width={88} height={28} radius={borderRadius.full} accessibilityLabel="Loading order status" />
          </View>
          <View style={styles.skeletonRow}>
            <Skeleton width="30%" height={14} accessibilityLabel="Loading order date" />
            <Skeleton width="24%" height={18} accessibilityLabel="Loading order total" />
          </View>
          <Skeleton width="36%" height={16} accessibilityLabel="Loading order" />
        </View>
      ))}
    </View>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  content: { flex: 1 },
  centred: { flex: 1, justifyContent: "center" },
  list: { gap: 12, paddingHorizontal: spacing.md, paddingTop: spacing.xs, paddingBottom: spacing.lg },
  footer: { minHeight: 60, alignItems: "center", justifyContent: "center", gap: spacing.xs },
  footerText: { ...typography.body, color: colors.textMuted, textAlign: "center" },
  retry: { minWidth: 44, minHeight: 44, justifyContent: "center", paddingHorizontal: spacing.md },
  retryText: { ...typography.button, color: colors.primary },
  skeletonCard: { gap: 14, padding: spacing.md, borderRadius: borderRadius.lg, borderWidth: 1, borderColor: colors.border },
  skeletonRow: { flexDirection: "row", alignItems: "center", justifyContent: "space-between" },
});
