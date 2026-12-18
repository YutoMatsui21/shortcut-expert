import { naturalInputOperation } from "./natural-input-mode.ts";

function fixtureMode(argv: readonly string[]) {
  const osAcceptance = argv.includes("--os-notification-acceptance");
  const isolatedNotificationProbe =
    osAcceptance && argv.includes("--isolated-notification-probe");
  const uiAcceptance = argv.includes("--ui-acceptance");
  const migration = argv.includes("--migration-smoke");
  const fixture =
    osAcceptance ||
    uiAcceptance ||
    argv.includes("--coach-smoke") ||
    argv.includes("--storage-smoke") ||
    migration;
  return {
    osAcceptance,
    isolatedNotificationProbe,
    uiAcceptance,
    migration,
    fixture,
  };
}

function diagnosticMode(
  argv: readonly string[],
  fixture: boolean,
  naturalOperation: ReturnType<typeof naturalInputOperation>,
) {
  const windowDiagnostics =
    !fixture &&
    naturalOperation === "ALL" &&
    argv.includes("--caption-diagnostics");
  return {
    naturalOperation,
    windowDiagnostics,
    validation: fixture || naturalOperation !== null,
  };
}

function backgroundMode(
  argv: readonly string[],
  fixture: boolean,
  activation: boolean,
): boolean {
  return fixture
    ? activation && argv.includes("--login-startup-smoke")
    : argv.includes("shortcut-expert-login-startup") ||
        argv.includes("--login-startup");
}

function activationMode(argv: readonly string[], fixture: boolean) {
  const activation = fixture && argv.includes("--activation-smoke");
  return {
    activation,
    activationFailure:
      activation && argv.includes("--activation-failure-smoke"),
    activationStopped:
      activation && argv.includes("--activation-stopped-smoke"),
  };
}

function displayMode(
  mode: ReturnType<typeof fixtureMode>,
  signInSmoke: boolean,
) {
  const { fixture, osAcceptance, uiAcceptance, isolatedNotificationProbe } =
    mode;
  if (isolatedNotificationProbe)
    return { showTray: false, systemNotifications: true };
  return {
    showTray: !fixture || osAcceptance || uiAcceptance || signInSmoke,
    systemNotifications: !fixture || osAcceptance,
  };
}

// Secondary smoke flags only select a runner after a fixture entry was requested.
export function startupMode(argv: readonly string[]) {
  const fixtureOptions = fixtureMode(argv);
  const {
    osAcceptance,
    isolatedNotificationProbe,
    uiAcceptance,
    migration,
    fixture,
  } = fixtureOptions;
  const naturalOperation = naturalInputOperation(argv);
  const activation = activationMode(argv, fixture);
  const isolatedAutomation =
    !fixture &&
    naturalOperation === "ALL" &&
    argv.includes("--isolated-automation");
  const display = isolatedAutomation
    ? { showTray: false, systemNotifications: false }
    : displayMode(
        fixtureOptions,
        activation.activation && argv.includes("--login-startup-smoke"),
      );
  return {
    background:
      isolatedAutomation ||
      backgroundMode(argv, fixture, activation.activation),
    isolatedAutomation,
    isolatedNotificationProbe,
    fixture,
    osAcceptance,
    uiAcceptance,
    ...diagnosticMode(argv, fixture, naturalOperation),
    migration,
    ...activation,
    comparison: fixture && argv.includes("--comparison-smoke"),
    customNotificationSmoke:
      fixture && !osAcceptance && argv.includes("--custom-notification-smoke"),
    settings: argv.includes("--settings-smoke"),
    uiExit: argv.includes("--ui-acceptance-exit"),
    ...display,
  };
}

export type StartupMode = ReturnType<typeof startupMode>;
