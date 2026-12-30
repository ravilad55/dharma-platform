import { StatusBar } from "react-native";
import { Stack } from "expo-router";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";

// Loaded with the app, so that a remembered food PIN code is removed at every end of a session, also one that ends before any screen is open.
import "../src/features/food/pinStore";

const queryClient = new QueryClient();

export default function RootLayout() {
  return (
    <QueryClientProvider client={queryClient}>
      {/* The screens are white and reach under the status bar; without this, Android draws its time and battery in white too. */}
      <StatusBar barStyle="dark-content" />
      <Stack screenOptions={{ headerShown: false }} />
    </QueryClientProvider>
  );
}
