# Dependency upgrade record

Captured on 2026-08-07 for the Expo SDK 57 client.

## Backend maintenance line

- `Microsoft.AspNetCore.*`, EF Core, MVC Test Hosting, SignalR Client, and
  HealthChecks packages now use the current stable .NET 9 patch line `9.0.18`.
- `Microsoft.Extensions.Caching.Hybrid` moved from the preview
  `9.0.0-preview.9.24507.7` package to stable `9.10.0`.
- `Microsoft.Extensions.Caching.StackExchangeRedis` is aligned to the .NET 9
  stable line at `9.0.18`, and `Microsoft.Extensions.Http.Resilience` is
  aligned to `9.10.0`.
- These are maintenance-line upgrades only. .NET 10 is intentionally not
  mixed into this change: it is a separate LTS migration that needs its own
  compile, integration, migration, container, and full-suite evidence.
- NuGet vulnerability audit reported no vulnerable packages for the API
  project from the current `api.nuget.org` source. Full dependency runtime
  verification still requires the Docker Desktop integration suite.

## Current compatible set

- `npx expo install --check`: dependencies are up to date for SDK 57.
- `npx expo-doctor`: 20/20 checks passed.
- Expo SDK 57 requires Node `22.13.x` or newer. The repository now pins the
  supported Node 22 line in `AccessCity.App/.nvmrc`, package engines, and CI;
  this removes the previous Node 20 CI mismatch.
- `@playwright/test`: upgraded to `^1.62.1` and locked to 1.62.1. This is
  independently upgradeable from the Expo runtime; the app-wide Node
  requirement is the Expo SDK 57 minimum of Node `22.13.x` or newer.
- `npm audit --audit-level=high`: zero vulnerabilities.

## Deprecated transitive packages

`npm ci` still reports `inflight`, `abab`, `glob@7`, `whatwg-encoding`, and
`domexception`. Dependency-tree inspection attributes these to the Jest 29 /
jsdom 20 chain required by `jest-expo@57.0.3`; they are test-only transitive
packages, not Expo production runtime dependencies. They are intentionally not
replaced with broad `overrides`: forcing Jest 30 or jsdom 26 into the Expo 57
adapter would create an unverified test-runtime compatibility change.

Recheck this decision when a newer `jest-expo` release supports the project's
Expo SDK and Jest major. Until then, CI treats zero vulnerabilities, Expo
compatibility, lint, typecheck, unit tests, web export, and real staging E2E as
the release gates, while this upstream warning remains visible rather than
silenced.
