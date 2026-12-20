import React from "react";
import { StatusBar } from "react-native";
import { Stack, usePathname } from "expo-router";

export default function OnboardingLayout() {
  // Only the first page is burgundy.
  const onBurgundy = usePathname().endsWith("onboarding-1");
  return (
    <>
      <StatusBar barStyle={onBurgundy ? "light-content" : "dark-content"} />
      <Stack
        screenOptions={{
          headerShown: false,
          animation: "slide_from_right",
        }}
      />
    </>
  );
}
