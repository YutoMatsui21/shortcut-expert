import {
  standardAppLaunches,
  type StandardApp,
  type StandardAppLaunch,
} from "./standard-app-launch.ts";

export type OperationId =
  | "W01"
  | "W02"
  | "W03"
  | "W04"
  | "W05"
  | "W06"
  | "W07"
  | "W08"
  | "W09"
  | "W10"
  | "W11"
  | "W12"
  | "W18"
  | "W13"
  | "W14"
  | StandardAppLaunch["id"];
export type Bounds = { x: number; y: number; width: number; height: number };
export type Observation = {
  id: string;
  operation: OperationId;
  origin: "mouse" | "key";
  date: string;
  shortcut: string | null;
  monitor: Bounds | null;
};
// Protocol v2 expands the transport without asserting new detector capabilities.
export type CapabilityProfile = "legacy-window-v1" | "unverified";
export type WindowEvidenceResult = {
  app: string;
  operation: string;
  before: { state: string; arranged: boolean | null };
  after: { state: string };
  moving: boolean;
  elevated: boolean;
  targetMatched: boolean;
  inputAgeMs: number;
  monitor: Bounds | null;
  afterArranged: boolean | null;
  fromMonitor: Bounds | null;
  toMonitor: Bounds | null;
  moveDirection: "left" | "right" | null;
  moveConfirmed?: boolean;
  twoDisplayLayoutConfirmed?: boolean;
};
export type IndependentProof =
  | {
      kind: "standard-app-launch";
      app: StandardApp;
      route:
        | StandardAppLaunch["keyRoute"]
        | "start-click"
        | "search-click"
        | "taskbar-click"
        | "start-context-click"
        | "taskbar-context-click"
        | "desktop-shortcut";
      result: "new-window" | "foreground-confirmed";
      inputAgeMs: number;
    }
  | {
      kind: "switch";
      route: "direct-click" | "alt-tab";
      windowsDifferent: true;
      eligible: true;
      foregroundMatched: true;
      inputAgeMs: number;
      settleMs: number;
      monitor: Bounds | null;
    }
  | {
      kind: "monitor-move";
      route: "caption-drag" | "win-shift-left" | "win-shift-right";
      moveConfirmed: true;
      layoutStable: true;
      inputAgeMs: number;
      fromMonitor: Bounds;
      toMonitor: Bounds;
      moveDirection: "left" | "right" | null;
      twoDisplayLayoutConfirmed: boolean;
    }
  | {
      kind: "state";
      route:
        | "inactive-max-button"
        | "inactive-min-button"
        | "inactive-state-fallback"
        | "max-button"
        | "min-button"
        | "caption-double-click"
        | "caption-top-drag"
        | "mouse-state-fallback"
        | "win-up"
        | "win-down";
      action: "maximize" | "restore" | "minimize";
      before: "normal" | "maximized";
      after: "normal" | "maximized" | "minimized";
      beforeArranged: boolean | null;
      afterArranged: boolean | null;
      inputAgeMs: number;
      monitor: Bounds | null;
    }
  | {
      kind: "placement";
      route: "caption-edge-drag" | "win-held-arrows";
      shape:
        | "left-half"
        | "right-half"
        | "left-top"
        | "right-top"
        | "left-bottom"
        | "right-bottom";
      placementConfirmed: true;
      layoutStable: true;
      inputAgeMs: number;
      monitor: Bounds;
    }
  | ({
      kind: "close";
      route: "close-button" | "accessibility-close-button" | "alt-f4";
      inputAgeMs: number;
      monitor: Bounds | null;
    } & (
      | { destroyed: true; hidden?: never }
      | { hidden: true; destroyed?: never }
    ))
  | {
      kind: "taskbar";
      route:
        | "taskbar-click"
        | "taskbar-shift-click"
        | "win-shift-digit"
        | "win-digit"
        | "start-click"
        | "search-click";
      result?: "additional-window" | "new-window" | "existing-window";
      slot: number;
      mappingConfirmed: true;
      snapshotAgeMs: number;
      confirmationAgeMs: number;
      monitor: Bounds | null;
    };
export type IndependentResultsEvidence = {
  kind: "independent-results";
  profile: "independent-results-v1";
  targetMatched: true;
  released: true;
  final: true;
  results: IndependentProof[];
};
export type Evidence =
  | IndependentResultsEvidence
  | {
      kind: "caption-click";
      profile: "caption-click-v1";
      terminal: "maximized" | "minimized" | null;
      switched: boolean;
      targetMatched: boolean;
      released: boolean;
      inputAgeMs: number;
      monitor: Bounds | null;
    }
  | {
      kind: "compound-drag";
      profile: "compound-drag-v1";
      terminal:
        | "maximized"
        | "left-top"
        | "right-top"
        | "left-bottom"
        | "right-bottom";
      targetMatched: boolean;
      released: boolean;
      layoutStable: boolean;
      inputAgeMs: number;
      fromMonitor: Bounds;
      toMonitor: Bounds;
      moveDirection: "left" | "right" | null;
      terminalEquivalent: boolean;
      twoDisplayLayoutConfirmed?: boolean;
    }
  | {
      kind: "window-close";
      profile: "window-close-v1";
      targetMatched: boolean;
      destroyed: boolean;
      inputAgeMs: number;
      monitor: Bounds | null;
    }
  | {
      kind: "placement";
      profile: "placement-v1";
      shape:
        | "left-half"
        | "right-half"
        | "left-top"
        | "right-top"
        | "left-bottom"
        | "right-bottom";
      targetMatched: boolean;
      inputAgeMs: number;
      monitorChanged: boolean;
      monitor: Bounds;
    }
  | {
      kind: "window-switch";
      profile: "window-switch-v1";
      windowsDifferent: boolean;
      eligible: boolean;
      inputTargetMatched: boolean;
      foregroundMatched: boolean;
      inputAgeMs: number;
      settleMs: number;
      monitor: Bounds | null;
    }
  | {
      kind: "taskbar-input";
      profile: "taskbar-input-v1";
      slot: number | null;
      mappingConfirmed: boolean;
      snapshotAgeMs: number;
      confirmationAgeMs: number;
      monitor: Bounds | null;
    }
  | {
      kind: "snap-invocation";
      profile: "snap-invocation-v1";
      targetMatched: boolean;
      eligible: boolean;
      settingsEnabled: boolean | null;
      buttonSource: "title-rect" | "hit-fallback" | null;
      dwellMs: number;
      inputAgeMs: number;
      monitor: Bounds | null;
    }
  | { kind: "window"; profile: CapabilityProfile; result: WindowEvidenceResult }
  | {
      kind: "shell-display";
      profile: "unverified";
      feature: "task-view" | "snap-layout";
      wasVisible: boolean | null;
      visible: boolean | null;
      targetMatched: boolean | null;
    }
  | {
      kind: "activation";
      profile: "unverified";
      slot: number | null;
      appMatched: boolean | null;
      targetMatched: boolean | null;
      individualEquivalent: boolean | null;
      result: "launched" | "activated" | "unknown";
    }
  | {
      kind: "global";
      profile: "unverified";
      feature: "desktop" | "minimize-all";
      targetsKnown: boolean | null;
      resultConfirmed: boolean | null;
    };
export type CandidateV2 = {
  type: "candidate";
  protocolVersion: 2;
  generation: number;
  sequence: number;
  transaction: number;
  date: string;
  origin: "mouse" | "key" | "unknown";
  route: string;
  injected: boolean;
  conflicted: boolean;
  evidence: Evidence;
};
export type ObserverCandidate = CandidateV2;
export type Counts = Record<
  string,
  Partial<Record<OperationId, { mouse: number; key: number }>>
>;
export type LearningState = "learning" | "mastered" | "excluded";
export type Settings = {
  muted: OperationId[];
  opened: boolean;
  states?: Partial<Record<OperationId, LearningState>>;
  normalBounds?: Bounds;
  recordingEnabled?: boolean;
};
export type LoginStartupState = {
  available: boolean;
  enabled: boolean;
  error: string | null;
};
export type SnapshotErrorKind =
  | "record-save"
  | "settings-save"
  | "storage"
  | "clock"
  | "observer";
export type Snapshot = {
  counts: Counts;
  settings: Settings;
  coverage?: import("./storage.ts").CoverageDays;
  revision?: number;
  observing: boolean;
  resumingAfterSleep?: boolean;
  notificationsPaused: boolean;
  error: string | null;
  errorKind?: SnapshotErrorKind | null;
  pendingSave: boolean;
  canRetrySave?: boolean;
  windowMaximized?: boolean;
  loginStartup?: LoginStartupState;
  stateVersion?: number;
};
export type ShortcutNoticeItem = {
  operation: OperationId;
  label: string;
  shortcut: string;
};
export type ShortcutNotice = ShortcutNoticeItem & {
  items?: ShortcutNoticeItem[];
};
export type CoachBridge = {
  getLearning(): Promise<import("./learning.ts").LearningReadModel>;
  getRecordSummary(
    query?: import("./records.ts").RecordsQuery,
  ): Promise<import("./records.ts").RecordsReadModel>;
  windowCommand(command: "minimize" | "maximize" | "hide"): Promise<void>;
  getRecords?(
    from: string,
    to: string,
  ): Promise<import("./storage.ts").RecordRange>;
  getSnapshot(): Promise<Snapshot>;
  command(
    command:
      | "pause-notifications"
      | "resume-notifications"
      | "stop"
      | "start"
      | "retry-save"
      | "quit"
      | "enable-startup"
      | "disable-startup",
  ): Promise<Snapshot>;
  setLearningState(
    operation: OperationId,
    state: LearningState,
  ): Promise<Snapshot>;
  requestDelete(): Promise<string>;
  cancelDelete(token: string): Promise<void>;
  deleteCounts(token: string): Promise<Snapshot>;
  subscribe(listener: (snapshot: Snapshot) => void): () => void;
};

// Historical IDs remain valid for storage parsing; release UI uses learningOperations.
export const operations: {
  id: OperationId;
  label: string;
  shortcut: string;
  condition?: string;
  implemented: boolean;
}[] = [
  {
    id: "W01",
    label: "ウィンドウの切替",
    shortcut: "Alt + Tab",
    condition: "通常ウィンドウの直接クリック／Alt+Tab確定。実機受入は別途",
    implemented: true,
  },
  {
    id: "W02",
    label: "別画面へ移動",
    shortcut: "Win + Shift + ← / →",
    implemented: true,
  },
  { id: "W03", label: "最大化", shortcut: "Win + ↑", implemented: true },
  {
    id: "W04",
    label: "最大化解除・最小化",
    shortcut: "Win + ↓",
    condition: "同じウィンドウで必要に応じて繰り返す",
    implemented: true,
  },
  {
    id: "W05",
    label: "復元（W04へ統合）",
    shortcut: "Win + ↓",
    implemented: false,
  },
  {
    id: "W06",
    label: "左右半分に配置",
    shortcut: "Win + ← / →",
    implemented: true,
  },
  {
    id: "W07",
    label: "四隅に配置",
    shortcut: "Win + ← / →、続けて ↑ / ↓",
    condition: "Winを押したまま",
    implemented: true,
  },
  {
    id: "W08",
    label: "配置候補を呼び出す",
    shortcut: "Win + Z",
    implemented: false,
  },
  {
    id: "W09",
    label: "デスクトップ表示",
    shortcut: "Win + D",
    implemented: false,
  },
  {
    id: "W10",
    label: "タスクビュー",
    shortcut: "Win + Tab",
    implemented: false,
  },
  {
    id: "W11",
    label: "ウィンドウを閉じる",
    shortcut: "Alt + F4",
    implemented: true,
  },
  {
    id: "W12",
    label: "タスクバーのアプリを開く",
    shortcut: "Win + 1–9 / 0",
    implemented: true,
  },
  {
    id: "W18",
    label: "新しいウィンドウを開く",
    shortcut: "Win + Shift + 1–9 / 0",
    implemented: true,
  },
  ...Object.values(standardAppLaunches).map(({ id, label, keys }) => ({
    id,
    label,
    shortcut: keys.join(" + "),
    implemented: true,
  })),
];
