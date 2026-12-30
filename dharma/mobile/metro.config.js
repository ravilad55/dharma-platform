const { getDefaultConfig } = require("expo/metro-config");

const config = getDefaultConfig(__dirname);
config.transformer.babelTransformerPath = require.resolve("react-native-svg-transformer/expo");
config.resolver.assetExts = config.resolver.assetExts.filter((extension) => extension !== "svg");
config.resolver.sourceExts = [...config.resolver.sourceExts, "svg"];

// A release build writes these settings into the code, and Metro keeps that code for the next build. Without this line,
// a Production build could reuse the settings of an earlier QA build, for example a visible food marketplace.
const publicSettings = Object.entries(process.env).filter(([name]) => name.startsWith("EXPO_PUBLIC_")).sort();
config.cacheVersion = `${config.cacheVersion ?? ""} ${JSON.stringify(publicSettings)}`;

module.exports = config;
