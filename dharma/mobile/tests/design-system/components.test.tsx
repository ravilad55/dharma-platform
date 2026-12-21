import React from "react";
import { fireEvent, render } from "@testing-library/react-native";

import {
  BottomTabBar,
  DharmaButton,
  DharmaCheckbox,
  DharmaLogo,
  DharmaSearchBar,
  ExploreServices,
  FeatureRow,
  HomeGreeting,
  HomeHeader,
  MandalaBackground,
  OnboardingPagination,
  OtpInput,
  PasswordInput,
  PhoneInput,
  PrayingPersonIllustration,
  ServiceBadge,
  TempleIllustration,
  TrustItem,
  UpcomingBooking,
} from "../../src/design-system";

describe("Dharma Design System Components", () => {
  describe("DharmaLogo", () => {
    it("renders DHARMA text in default size", async () => {
      const screen = await render(<DharmaLogo />);
      expect(screen.getByLabelText("Dharma")).toBeTruthy();
    });

    it("renders in small and large size", async () => {
      const smallScreen = await render(<DharmaLogo size="small" />);
      expect(smallScreen.getByLabelText("Dharma")).toBeTruthy();

      const largeScreen = await render(<DharmaLogo size="large" />);
      expect(largeScreen.getByLabelText("Dharma")).toBeTruthy();
    });
  });

  describe("DharmaButton", () => {
    it("renders title and handles onPress", async () => {
      const onPress = jest.fn();
      const screen = await render(<DharmaButton title="Test Button" onPress={onPress} />);

      const button = screen.getByText("Test Button");
      await fireEvent.press(button);

      expect(onPress).toHaveBeenCalledTimes(1);
    });

    it("displays loading indicator when loading is true", async () => {
      const onPress = jest.fn();
      const screen = await render(
        <DharmaButton title="Submit" onPress={onPress} loading={true} />
      );

      expect(screen.queryByText("Submit")).toBeNull();
      expect(screen.getByLabelText("Submit loading")).toBeTruthy();

      await fireEvent.press(screen.getByLabelText("Submit loading"));
      expect(onPress).not.toHaveBeenCalled();
    });

    it("does not call onPress when disabled", async () => {
      const onPress = jest.fn();
      const screen = await render(
        <DharmaButton title="Disabled" onPress={onPress} disabled={true} />
      );

      await fireEvent.press(screen.getByText("Disabled"));
      expect(onPress).not.toHaveBeenCalled();
    });
  });

  describe("PhoneInput", () => {
    it("renders label, country code, and handles text input", async () => {
      const onChangeText = jest.fn();
      const screen = await render(
        <PhoneInput
          value=""
          onChangeText={onChangeText}
          label="Mobile Number"
          placeholder="Enter mobile number"
        />
      );

      expect(screen.getByText("Mobile Number")).toBeTruthy();
      expect(screen.getByText("+91")).toBeTruthy();

      const input = screen.getByPlaceholderText("Enter mobile number");
      await fireEvent.changeText(input, "9876543210");

      expect(onChangeText).toHaveBeenCalledWith("9876543210");
    });

    it("renders error message when error prop is provided", async () => {
      const screen = await render(
        <PhoneInput
          value=""
          onChangeText={jest.fn()}
          error="Invalid phone number"
        />
      );

      expect(screen.getByText("Invalid phone number")).toBeTruthy();
    });
  });

  describe("PasswordInput", () => {
    it("renders password input and handles show/hide toggle", async () => {
      const onChangeText = jest.fn();
      const screen = await render(
        <PasswordInput
          value="mySecret"
          onChangeText={onChangeText}
          label="Password"
          placeholder="Enter your password"
        />
      );

      const input = screen.getByPlaceholderText("Enter your password");
      expect(input.props.secureTextEntry).toBe(true);

      const toggleButton = screen.getByLabelText("Show password");
      await fireEvent.press(toggleButton);

      expect(input.props.secureTextEntry).toBe(false);
    });

    it("renders error message when error is present", async () => {
      const screen = await render(
        <PasswordInput
          value=""
          onChangeText={jest.fn()}
          error="Password is required"
        />
      );

      expect(screen.getByText("Password is required")).toBeTruthy();
    });
  });

  describe("DharmaCheckbox", () => {
    it("renders label and toggles on press", async () => {
      const onToggle = jest.fn();
      const screen = await render(
        <DharmaCheckbox
          label="Remember me"
          checked={false}
          onToggle={onToggle}
        />
      );

      expect(screen.getByText("Remember me")).toBeTruthy();
      const checkbox = screen.getByLabelText("Remember me");
      await fireEvent.press(checkbox);

      expect(onToggle).toHaveBeenCalledTimes(1);
    });
  });

  describe("OtpInput", () => {
    it("renders 6 digit cells and handles input", async () => {
      const onChangeText = jest.fn();
      const screen = await render(
        <OtpInput
          value="123"
          onChangeText={onChangeText}
        />
      );

      expect(screen.getByText("1")).toBeTruthy();
      expect(screen.getByText("2")).toBeTruthy();
      expect(screen.getByText("3")).toBeTruthy();

      const input = screen.getByLabelText("6-digit verification code");
      await fireEvent.changeText(input, "123456");

      expect(onChangeText).toHaveBeenCalledWith("123456");
    });

    it("displays error message when error is provided", async () => {
      const screen = await render(
        <OtpInput
          value=""
          onChangeText={jest.fn()}
          error="Invalid verification code"
        />
      );

      expect(screen.getByText("Invalid verification code")).toBeTruthy();
    });
  });

  describe("Onboarding Components", () => {
    it("renders ServiceBadge with accessible label", async () => {
      const screen = await render(
        <ServiceBadge type="pandits" label="Pandits" />
      );
      expect(screen.getByText("Pandits")).toBeTruthy();
      expect(screen.getByLabelText("Pandits")).toBeTruthy();
    });

    it("renders FeatureRow with title and subtitle", async () => {
      const screen = await render(
        <FeatureRow
          type="samagri"
          title="Pooja Samagri"
          subtitle="Pure & authentic items"
        />
      );
      expect(screen.getByText("Pooja Samagri")).toBeTruthy();
      expect(screen.getByText("Pure & authentic items")).toBeTruthy();
    });

    it("renders TrustItem with label", async () => {
      const screen = await render(
        <TrustItem type="booking" title="Easy Booking" />
      );
      expect(screen.getByText("Easy Booking")).toBeTruthy();
    });

    it("renders OnboardingPagination with active and inactive indicators", async () => {
      const screen = await render(
        <OnboardingPagination currentStep={2} totalSteps={3} />
      );
      expect(screen.getByLabelText("Step 2 of 3")).toBeTruthy();
    });

    it("renders TempleIllustration, PrayingPersonIllustration, and MandalaBackground without errors", async () => {
      const screen = await render(
        <>
          <TempleIllustration />
          <PrayingPersonIllustration />
          <MandalaBackground />
        </>
      );
      expect(screen.toJSON()).toBeTruthy();
    });
  });

  describe("Home Components", () => {
    it("renders HomeHeader with location and notification badge", async () => {
      const screen = await render(
        <HomeHeader location="Mumbai, Maharashtra" unreadCount={3} />
      );
      expect(screen.getByText("Mumbai, Maharashtra")).toBeTruthy();
      expect(screen.getByText("3")).toBeTruthy();
    });

    it("renders HomeGreeting with user name and fallback", async () => {
      const screen = await render(<HomeGreeting displayName="Anita" />);
      expect(screen.getByText("Namaste, Anita 🙏")).toBeTruthy();
      expect(screen.getByText("What would you like to do today?")).toBeTruthy();

      const fallbackScreen = await render(<HomeGreeting displayName={null} />);
      expect(fallbackScreen.getByText("Namaste, Devotee 🙏")).toBeTruthy();
    });

    it("renders DharmaSearchBar and responds to input", async () => {
      const onChangeText = jest.fn();
      const screen = await render(
        <DharmaSearchBar
          value=""
          onChangeText={onChangeText}
          placeholder="Search Dharma..."
        />
      );

      const input = screen.getByPlaceholderText("Search Dharma...");
      expect(input).toBeTruthy();
      await fireEvent.changeText(input, "Pooja");
      expect(onChangeText).toHaveBeenCalledWith("Pooja");
    });

    it("renders ExploreServices with all 4 services", async () => {
      const onSelect = jest.fn();
      const screen = await render(<ExploreServices onSelectService={onSelect} />);

      expect(screen.getByText("Explore Services")).toBeTruthy();
      expect(screen.getByText("Pandits")).toBeTruthy();
      expect(screen.getByText("Pooja Samagri")).toBeTruthy();
      expect(screen.getByText("Pure Veg Restaurants")).toBeTruthy();
      expect(screen.getByText("Delivery Services")).toBeTruthy();

      await fireEvent.press(screen.getByTestId("service-card-pandits"));
      expect(onSelect).toHaveBeenCalledWith("pandits");
    });

    it("renders UpcomingBooking with active booking data", async () => {
      const sampleBooking = {
        id: "b-1",
        poojaName: "Griha Pravesh Pooja",
        panditName: "Pandit Rajesh Shastri",
        scheduledTime: "24 Aug 2026, 10:00 AM",
        status: "Confirmed",
      };

      const screen = await render(<UpcomingBooking booking={sampleBooking} />);
      expect(screen.getByText("Griha Pravesh Pooja")).toBeTruthy();
      expect(screen.getByText("Pandit Rajesh Shastri")).toBeTruthy();
      expect(screen.getByText("Confirmed")).toBeTruthy();
    });

    it("renders UpcomingBooking empty state", async () => {
      const screen = await render(<UpcomingBooking booking={null} />);
      expect(screen.getByText("No upcoming bookings")).toBeTruthy();
      expect(
        screen.getByText("Explore services to make your first sacred booking")
      ).toBeTruthy();
    });

    it("renders BottomTabBar and handles tab clicks", async () => {
      const onTabPress = jest.fn();
      const screen = await render(
        <BottomTabBar activeTab="home" onTabPress={onTabPress} />
      );

      expect(screen.getByText("Home")).toBeTruthy();
      expect(screen.getByText("Categories")).toBeTruthy();
      expect(screen.getByText("Cart")).toBeTruthy();
      expect(screen.getByText("Orders")).toBeTruthy();
      expect(screen.getByText("Profile")).toBeTruthy();
      expect(screen.queryByText("Bookings")).toBeNull();
      expect(screen.queryByText("Notifications")).toBeNull();

      await fireEvent.press(screen.getByTestId("tab-categories"));
      expect(onTabPress).toHaveBeenCalledWith("categories");
    });

    it.each([[0, "Cart", null], [1, "Cart, 1 item", "1"], [12, "Cart, 12 items", "12"], [120, "Cart, 120 items", "99+"]])("shows %i units in the cart", async (cartCount, label, badge) => {
      const screen = await render(<BottomTabBar activeTab="home" cartCount={cartCount} />);
      expect(screen.getByTestId("tab-cart").props.accessibilityLabel).toBe(label);
      if (badge) expect(screen.getByText(badge)).toBeTruthy();
    });

    it("shows a microphone only where voice search exists", async () => {
      const screen = await render(<DharmaSearchBar value="" />);
      expect(screen.queryByLabelText("Voice search")).toBeNull();
      await screen.rerender(<DharmaSearchBar value="" onMicPress={jest.fn()} />);
      expect(screen.getByLabelText("Voice search")).toBeTruthy();
    });
  });
});
