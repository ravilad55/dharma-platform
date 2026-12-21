import { colors } from "../../src/design-system/tokens";

const luminance = (hex: string) => {
  const [r, g, b] = [1, 3, 5].map((index) => parseInt(hex.slice(index, index + 2), 16) / 255).map((c) => (c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4));
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
};
const contrast = (a: string, b: string) => {
  const [light, dark] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (light + 0.05) / (dark + 0.05);
};

/** Text and the backgrounds it is used on. WCAG 2.2, criterion 1.4.3: 4.5:1 for small text. */
const pairs: [keyof typeof colors, (keyof typeof colors)[]][] = [
  ["text", ["white", "warmCreamLight", "warmCreamDark", "saffronLight"]],
  ["textMuted", ["white"]],
  ["textOnSoft", ["white", "warmCreamLight", "warmCreamDark", "primaryLight"]],
  ["textSubtle", ["white"]],
  ["primary", ["white", "warmCreamLight", "primaryLight"]],
  ["saffron", ["primary"]],
  ["white", ["primary", "textSubtle", "error"]],
  ["greenText", ["white", "greenLight"]],
  ["saffronText", ["white", "saffronLight"]],
  ["error", ["white"]],
  ["errorText", ["white", "warmCreamLight", "errorLight", "saffronLight"]],
];

describe("text contrast", () => {
  it.each(pairs.flatMap(([text, backgrounds]) => backgrounds.map((background) => [text, background] as const)))("%s on %s is at least 4.5:1", (text, background) => {
    expect(contrast(colors[text], colors[background])).toBeGreaterThanOrEqual(4.5);
  });

  it("the outline of a control is at least 3:1 on white", () => {
    expect(contrast(colors.controlBorder, colors.white)).toBeGreaterThanOrEqual(3);
  });
});
