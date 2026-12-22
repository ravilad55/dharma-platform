import React, { useRef, useState } from "react";
import { router } from "expo-router";

import { useAuthStore } from "../../auth/store";
import { ConfirmDialog, DharmaButton } from "../../design-system";
import { useCheckout } from "../orders/checkoutStore";

/** Logging out takes a new code by SMS to undo, so it asks first. */
export function LogOut() {
  const logout = useAuthStore((state) => state.logout);
  const { attempt } = useCheckout();
  const [asking, setAsking] = useState(false);
  const [leaving, setLeaving] = useState(false);
  const started = useRef(false);

  const signOut = () => {
    if (started.current) return;
    started.current = true;
    setLeaving(true);
    void logout().finally(() => router.replace("/(public)/login"));
  };

  return (
    <>
      <DharmaButton testID="logout" title="Log Out" variant="outline" onPress={() => setAsking(true)} />
      <ConfirmDialog
        visible={asking}
        testID="logout-question"
        title="Do you want to log out?"
        message={attempt ? "Your last order is not confirmed yet. You can finish it when you log in again on this device." : "You need your phone number to log in again."}
        confirmLabel="Yes, Log Out"
        cancelLabel="Stay Logged In"
        confirmTestID="logout-confirm"
        cancelTestID="logout-stay"
        busy={leaving}
        onConfirm={signOut}
        onCancel={() => setAsking(false)}
      />
    </>
  );
}
