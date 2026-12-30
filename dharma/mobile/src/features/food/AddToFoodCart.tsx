import React, { useState } from "react";
import { StyleSheet, View } from "react-native";

import type { FoodDishDetails } from "../../api/food";
import { addFoodCartItem, type FoodCartConflict, getFoodCartConflict } from "../../api/foodCart";
import { colors, ConfirmDialog, DharmaButton, Notice, spacing, Stepper } from "../../design-system";
import { conflictText, refusalText } from "./cartText";
import { type DishChoices, missingChoices } from "./dishChoices";
import { useFoodCartChange } from "./useFoodCart";

export const MAX_QUANTITY = 99;

/** Quantity and button under a dish. Only ids and the quantity are sent. A cart of another place is replaced only after a question. */
export function AddToFoodCart({ details, choices }: { details: FoodDishDetails; choices: DishChoices }) {
  const { dish, outletId } = details;
  const change = useFoodCartChange();
  const [quantity, setQuantity] = useState(1);
  const [message, setMessage] = useState<{ tone: "success" | "error"; text: string } | null>(null);
  const [conflict, setConflict] = useState<FoodCartConflict | null>(null);
  const missing = missingChoices(details, choices);

  const add = (replaceVersion?: number) => {
    setMessage(null);
    const item = { outletId, itemId: dish.id, sizeId: choices.sizeId, addOnIds: Object.values(choices.addOns).flat(), quantity, replaceVersion };
    change.mutate(() => addFoodCartItem(item), {
      onSuccess: () => {
        setConflict(null);
        setQuantity(1);
        setMessage({ tone: "success", text: `${dish.name} is in your food cart.` });
      },
      onError: (error) => {
        // Also after a "yes": the cart may have changed in the meantime, and then the customer is asked again.
        const inTheWay = getFoodCartConflict(error);
        setConflict(inTheWay);
        if (!inTheWay) setMessage({ tone: "error", text: refusalText(error) });
      },
    });
  };
  const question = conflict ? conflictText(conflict) : null;

  return (
    <View style={styles.bar} testID="add-to-food-cart">
      {message ? <Notice testID="add-message" tone={message.tone} message={message.text} /> : null}
      <View style={styles.row}>
        <Stepper
          quantity={quantity}
          quantityLabel={`Quantity ${quantity}`}
          quantityTestID="add-quantity"
          lessLabel="One less"
          lessDisabled={change.isPending || quantity <= 1}
          onLess={() => setQuantity(quantity - 1)}
          moreLabel="One more"
          moreDisabled={change.isPending || quantity >= MAX_QUANTITY}
          onMore={() => setQuantity(quantity + 1)}
        />
        <DharmaButton testID="add-button" title={missing.length ? missing[0] : "Add to Food Cart"} disabled={missing.length > 0} loading={change.isPending && !conflict} onPress={() => add()} style={styles.button} />
      </View>
      {conflict && question ? (
        <ConfirmDialog visible testID="replace-dialog" title={question.title} message={question.message} confirmLabel={question.confirm} cancelLabel={question.cancel} confirmTestID="replace-yes" cancelTestID="replace-no" busy={change.isPending} onConfirm={() => add(conflict.version)} onCancel={() => setConflict(null)} />
      ) : null}
    </View>
  );
}

const styles = StyleSheet.create({
  bar: { gap: spacing.sm, paddingHorizontal: spacing.md, paddingVertical: 12, borderTopWidth: 1, borderColor: colors.border, backgroundColor: colors.white },
  row: { flexDirection: "row", alignItems: "center", gap: 12 },
  button: { flex: 1 },
});
