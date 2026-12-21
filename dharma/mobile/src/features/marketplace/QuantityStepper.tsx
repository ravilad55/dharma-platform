import React from "react";

import { Stepper } from "../../design-system";

/** How many units to add, at least one. There is no upper limit here: the server decides what it accepts. */
export function QuantityStepper({ quantity, disabled, onChange }: { quantity: number; disabled: boolean; onChange: (quantity: number) => void }) {
  return (
    <Stepper
      quantity={quantity}
      quantityLabel={`Quantity ${quantity}`}
      quantityTestID="quantity"
      lessLabel="Decrease quantity"
      lessDisabled={disabled || quantity <= 1}
      onLess={() => onChange(Math.max(1, quantity - 1))}
      moreLabel="Increase quantity"
      moreDisabled={disabled}
      onMore={() => onChange(quantity + 1)}
      style={{ minWidth: 144 }}
    />
  );
}
