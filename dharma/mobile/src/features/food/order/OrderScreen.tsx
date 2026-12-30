import React from "react";
import { StyleSheet, View } from "react-native";

import type { FoodOrder } from "../../../api/foodOrders";
import { ErrorState, Skeleton, spacing } from "../../../design-system";
import { problemOf, problemText } from "../useFood";
import type { useFoodOrder } from "./useFoodOrders";

/** What every screen about one food order shows until the order is there. An order of somebody else looks like one that does not exist. */
export function WithOrder({ query, orderId, children }: { query: ReturnType<typeof useFoodOrder>; orderId: string; children: (order: FoodOrder) => React.ReactNode }) {
  const problem = problemOf(query.error);
  if (!orderId || problem === "missing") return <ErrorState testID="food-order-missing" title="Order not found" message="This food order could not be found. It may belong to another account." style={styles.fill} />;
  if (query.data) return children(query.data);
  if (query.isError) return <ErrorState testID="food-order-error" title="The order could not be loaded" message={`Nothing about your order has changed. ${problemText[problem ?? "failed"]}`} onRetry={() => void query.refetch()} style={styles.fill} />;
  return (
    <View testID="food-order-loading" style={styles.loading}>
      <Skeleton height={120} accessibilityLabel="Loading the order" />
      <Skeleton height={96} />
      <Skeleton height={96} />
    </View>
  );
}

const styles = StyleSheet.create({ fill: { flex: 1 }, loading: { gap: spacing.md, padding: spacing.md } });
