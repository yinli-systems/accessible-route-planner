const SENTRY_PLUGIN = '@sentry/react-native/expo';

const isTruthy = (value) => ['1', 'true', 'yes'].includes(String(value || '').trim().toLowerCase());

module.exports = ({ config }) => {
  const organization = process.env.SENTRY_ORG?.trim();
  const project = process.env.SENTRY_PROJECT?.trim();
  const authToken = process.env.SENTRY_AUTH_TOKEN?.trim();
  const sentryConfigured = Boolean(organization && project && authToken);
  const requireSentry = isTruthy(process.env.ACCESSCITY_REQUIRE_SENTRY) || isTruthy(process.env.EAS_BUILD);

  if (requireSentry && !sentryConfigured) {
    throw new Error(
      'Sentry is required for this build. Set SENTRY_ORG, SENTRY_PROJECT, and SENTRY_AUTH_TOKEN.',
    );
  }

  const plugins = (config.plugins || []).flatMap((plugin) => {
    const pluginName = Array.isArray(plugin) ? plugin[0] : plugin;

    if (pluginName !== SENTRY_PLUGIN) {
      return [plugin];
    }

    if (!sentryConfigured) {
      return [];
    }

    const existingOptions = Array.isArray(plugin) && plugin[1] ? plugin[1] : {};
    return [[SENTRY_PLUGIN, { ...existingOptions, organization, project }]];
  });

  return { ...config, plugins };
};
