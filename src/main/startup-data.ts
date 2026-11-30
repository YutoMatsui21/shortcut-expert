import { mkdirSync, mkdtempSync, readdirSync } from "node:fs";
import { join, basename } from "node:path";
import { app } from "electron";
import type { StartupMode } from "./startup-mode.ts";

function validateStartupData(mode: StartupMode): void {
  if (mode.osAcceptance && !app.isPackaged) {
    console.error("V01_REQUIRES_INSTALLED_NSIS");
    app.exit(1);
  }
  if (mode.naturalOperation !== null)
    requireIsolatedNaturalAcceptanceData(mode.fixture);
}

function requireIsolatedNaturalAcceptanceData(fixture: boolean): void {
  const canUsePackagedApp = !fixture && app.isPackaged;
  if (!canUsePackagedApp || !emptyValidationDirectory())
    throw new Error(
      "Natural acceptance requires packaged app and a new empty isolated directory",
    );
}

function emptyValidationDirectory(): boolean {
  const path = process.env.COACH_TEST_DATA_DIR;
  return !!path && readdirSync(path).length === 0;
}

function logFixtureIdentity(): void {
  console.log(
    "COACH_IDENTITY " +
      JSON.stringify({
        packaged: app.isPackaged,
        name: app.getName(),
        userDataDirectory: basename(app.getPath("userData")),
      }),
  );
}

function validationDirectory(): string {
  if (process.env.COACH_TEST_DATA_DIR) return process.env.COACH_TEST_DATA_DIR;
  const directory = app.isPackaged
    ? join(app.getPath("temp"), "window-shortcut-coach-tests")
    : join(app.getAppPath(), ".tools", "tests");
  mkdirSync(directory, { recursive: true });
  return mkdtempSync(join(directory, "coach-"));
}

function standardDirectory(): string {
  return app.isPackaged
    ? app.getPath("userData")
    : join(app.getAppPath(), ".tools", "coach-data");
}

// Runs before the instance lock, as Electron derives its identity from userData.
export function configureStartupData(mode: StartupMode): void {
  validateStartupData(mode);
  if (mode.fixture) logFixtureIdentity();
  const data = mode.validation ? validationDirectory() : standardDirectory();
  mkdirSync(data, { recursive: true });
  app.setPath("userData", data);
}
