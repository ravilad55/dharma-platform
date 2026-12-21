const load = (os: string) => {
  let result: object = {};
  jest.isolateModules(() => {
    jest.doMock("react-native", () => ({ Platform: { OS: os } }));
    result = jest.requireActual<typeof import("../../src/design-system/decorative")>("../../src/design-system/decorative").decorative;
  });
  return result;
};

afterEach(() => {
  jest.dontMock("react-native");
});

describe("decorative drawings", () => {
  it("get only a name that the DOM knows on the web", () => {
    expect(load("web")).toEqual({ "aria-hidden": true });
  });

  it.each(["android", "ios"])("are hidden from the screen reader on %s", (os) => {
    expect(load(os)).toEqual({ accessibilityElementsHidden: true, importantForAccessibility: "no-hide-descendants" });
  });
});
