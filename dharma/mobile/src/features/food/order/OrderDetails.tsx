import React from "react";
import { StyleSheet, Text, View } from "react-native";

import type { FoodOrder } from "../../../api/foodOrders";
import { colors, spacing, typography } from "../../../design-system";
import { AddressText } from "../../addresses/AddressText";
import { choicesText } from "../cartText";
import { AmountsCard, Card, CollectionText, DishLine, Section } from "./OrderParts";
import { momentText, momentTitle } from "./orderText";

/** Where the food goes, as it was when the order was placed. */
export function OrderPlace({ order }: { order: FoodOrder }) {
  const { address, contact } = order;
  if (order.fulfilment === "takeaway") {
    return (
      <Section title="Collect from">
        <Card testID="order-collection"><CollectionText outlet={order.outlet} collection={order.collection} /></Card>
      </Section>
    );
  }
  return (
    <Section title="Deliver to">
      <Card testID="order-address">
        {address ? <AddressText address={{ contactName: contact.name ?? "", contactPhone: contact.phone, addressLine1: address.line1, addressLine2: address.line2, city: address.city, state: address.state, postalCode: address.postalCode, country: address.country }} /> : <Text style={styles.text}>{contact.phone}</Text>}
      </Card>
    </Section>
  );
}

/** Only what has happened, with the time at which the server recorded it. What may come next is not shown, because nobody can promise it. */
export function OrderHistory({ order }: { order: FoodOrder }) {
  const history = order.history ?? [];
  if (history.length === 0) return null;
  return (
    <Section title="What has happened">
      <Card testID="order-history" style={styles.history}>
        {history.map(({ status, at }, index) => {
          const title = momentTitle(order, status);
          const last = index === history.length - 1;
          return (
            <View key={index} testID={`order-moment-${status}`} style={styles.moment} accessible accessibilityLabel={`${title}, ${momentText(at)}`}>
              <View style={[styles.dot, last && styles.dotLast]} />
              <View style={styles.momentTexts}>
                <Text style={[styles.text, last && styles.strong]}>{title}</Text>
                <Text style={styles.small}>{momentText(at)}</Text>
              </View>
            </View>
          );
        })}
      </Card>
    </Section>
  );
}

/** Dishes and prices as they were ordered, whatever the menu says now. */
export function OrderContent({ order }: { order: FoodOrder }) {
  return (
    <>
      <Section title="Dishes">
        <Card>
          {order.items.map((line, index) => <DishLine key={index} testID={`order-line-${index}`} first={index === 0} name={line.name} choices={choicesText(line)} quantity={line.quantity} unitPriceMinor={line.unitPriceMinor} lineTotalMinor={line.lineTotalMinor} currency={order.currency} />)}
        </Card>
      </Section>
      <Section title="Price">
        <AmountsCard amounts={order} fulfilment={order.fulfilment} totalMinor={order.totalMinor} totalLabel="Order total" />
      </Section>
    </>
  );
}

const styles = StyleSheet.create({
  text: { ...typography.body, color: colors.text },
  strong: { ...typography.bodyStrong },
  small: { ...typography.small, color: colors.textMuted },
  history: { gap: 12 },
  moment: { flexDirection: "row", gap: spacing.sm },
  momentTexts: { flex: 1 },
  dot: { width: 10, height: 10, marginTop: 6, borderRadius: 5, backgroundColor: colors.border },
  dotLast: { backgroundColor: colors.primary },
});
