export type RecordingMode = 'Disabled' | 'ReplayBufferAndHighlights' | 'FullMatch' | 'FullGame' | 'ManualOnly';
export type VideoCodec = 'H264' | 'H265';
export type CaptureSourceMode = 'AutoGameMonitorDxgi' | 'SpecificMonitorDxgi' | 'GameWindowWgc';
export type AudioTrackMode = 'SingleMixed' | 'DualTrack';
export type VideoResolutionPreset = 'P720' | 'P1080' | 'P1440' | 'P2160' | 'Native';
export type EncoderPreference = 'Auto' | 'Nvenc' | 'Amf' | 'Qsv' | 'X264';
export type ClipType = 'ManualReplay' | 'AutoHighlight' | 'FullMatch' | 'TrimmedExport';
export type TftQueueMode = 'normal' | 'ranked';
export type TimelineEventType =
  | 'Kill'
  | 'Death'
  | 'Assist'
  | 'Multikill'
  | 'Objective'
  | 'Bookmark'
  | 'MissionStart'
  | 'MissionEnd'
  | 'Victory'
  | 'TftRoundWin'
  | 'TftRoundLoss'
  | 'TftRoundHudWin'
  | 'TftRoundNonWin'
  | 'TftUnlockCue'
  | 'TftRoundDraw'
  | 'ValorantRoundWin'
  | 'ValorantRoundLoss'
  | 'Custom';
export type RecorderState = 'Idle' | 'Buffering' | 'RecordingMatch' | 'Error';
export type CloseWindowBehavior = 'Ask' | 'HideToTray' | 'ExitApp';
export type AppLanguage = 'zh-TW' | 'zh-CN' | 'en';

export interface TimelineEvent {
  id: string;
  clipId: string;
  eventType: TimelineEventType;
  label: string;
  offsetSeconds: number;
  timestampUtc: string;
  gameTimeSeconds?: number | null;
}

export interface HighlightChapter {
  id: string;
  label: string;
  startSeconds: number;
  endSeconds: number;
  gameStartSeconds?: number | null;
  gameEndSeconds?: number | null;
  recordedAtUtc?: string | null;
}

export interface TftBoardUnit {
  championId: string;
  stars: number;
  itemIds?: string[] | null;
}

export interface TftFinalBoard {
  units: TftBoardUnit[];
  setNumber?: number | null;
  /** Explicit same-match client major.minor; absent in older recordings. */
  gamePatch?: string | null;
}

export interface TftRecordedShopInput {
  action: string;
  source: string;
  offsetSeconds: number;
}

export interface ClipMetadata {
  recordingMode?: RecordingMode | null;
  championName?: string | null;
  characterName?: string | null;
  championId?: string | null;
  kills?: number | null;
  deaths?: number | null;
  assists?: number | null;
  result?: string | null;
  gameMode?: string | null;
  tftQueueMode?: TftQueueMode | null;
  missionName?: string | null;
  outcome?: string | null;
  audioTrackCount: number;
  encoderUsed?: string | null;
  resolution?: string | null;
  fps: number;
  sessionId?: string | null;
  gameSessionId?: string | null;
  gameSessionRecordingMode?: RecordingMode | null;
  gameSessionStartedAtUtc?: string | null;
  matchStartedAtUtc?: string | null;
  recordedAtUtc?: string | null;
  matchDurationSeconds?: number | null;
  chapters?: HighlightChapter[];
  shareTargetMb?: number | null;
  hasRebasedChapters?: boolean;
  tftFinalBoard?: TftFinalBoard | null;
  tftShopActionHints?: TftRecordedShopInput[] | null;
  recordingStartGameSeconds?: number | null;
}

export interface ClipRecord {
  id: string;
  gameId: string;
  gameName: string;
  title: string;
  filePath: string;
  thumbnailPath: string;
  createdAtUtc: string;
  durationSeconds: number;
  fileSizeBytes: number;
  clipType: ClipType;
  isFavorite: boolean;
  fileMissing?: boolean;
  deletedAtUtc?: string | null;
  metadata?: ClipMetadata | null;
  events: TimelineEvent[];
}

export interface GameEventFilter {
  recordKills: boolean;
  recordDeaths: boolean;
  recordAssists: boolean;
  recordMultikills: boolean;
  recordVictory: boolean;
  recordObjectives: boolean;
}

export interface GameProfile {
  gameId: string;
  displayName: string;
  processNames: string[];
  recordingMode: RecordingMode;
  isBuiltIn: boolean;
  modeConfirmed?: boolean;
  eventFilter: GameEventFilter;
  preRollSeconds: number;
  postRollSeconds: number;
  executablePath?: string | null;
  lastOpenedUtc?: string | null;
}

export interface HotkeySettings {
  saveReplay: string;
  toggleRecording: string;
  addBookmark: string;
}

export interface AudioSettings {
  captureSystemAudio: boolean;
  captureGameAudioOnly: boolean;
  captureGameAndDiscordAudio: boolean;
  systemDeviceId: string;
  systemVolume: number;
  captureMicrophone: boolean;
  microphoneDeviceId: string;
  microphoneVolume: number;
  trackMode: AudioTrackMode;
}

export type TftPlannerPosition = 'underOsd' | 'topLeft' | 'bottomLeft' | 'bottomRight';

export interface AppSettings {
  tftAugmentReviewEnabled?: boolean;
  tftCompSource?: TftCompSource;
  tftCompTitleLanguage?: TftCompTitleLanguage;
  tftDesktopPlannerShortcut?: string;
  tftOpponentLensPinned?: boolean;
  tftOpponentLensEnabled?: boolean;
  tftPlannerPosition?: TftPlannerPosition;
  tftPluginPromptDismissed?: boolean;
  tftRerollHotkey?: string;
  tftBuyXpHotkey?: string;
  settingsSchemaVersion?: number;
  language: AppLanguage;
  captureSource: CaptureSourceMode;
  monitorIndex: number;
  resolution: VideoResolutionPreset;
  fps: number;
  videoBitrateKbps: number;
  replayBufferSeconds: number;
  replayPostSeconds: number;
  videoCodec: VideoCodec;
  encoderPreference: EncoderPreference;
  audio: AudioSettings;
  hotkeys: HotkeySettings;
  outputDirectory: string;
  outputDirectoryIsCustom?: boolean;
  maxStorageGb: number;
  trashRetentionDays: number;
  autoCleanStorage: boolean;
  startWithWindows: boolean;
  startMinimizedToTray: boolean;
  autoHideToTrayOnRecording?: boolean;
  autoRestoreMainOnGameEnd?: boolean;
  enableMiniDashboard?: boolean;
  miniDashboardMonitorIndex?: number;
  miniDashboardLeft?: number | null;
  miniDashboardTop?: number | null;
  releaseWebViewOnTray: boolean;
  enableSoundFeedback: boolean;
  soundFeedbackVolume: number;
  enableToastOverlay: boolean;
  enableManualToastOverlay: boolean;
  enableAutoToastOverlay: boolean;
  enableDetectionToast: boolean;
  enableAutoEventToast: boolean;
  notificationScalePercent: number;
  autoDetectFullscreenGames: boolean;
  customFfmpegPath: string;
  gitHubRepo: string;
  autoCheckUpdates: boolean;
  uiZoomPercent: number;
  disclaimerAccepted: boolean;
  closeBehavior: CloseWindowBehavior;
  windowWidth?: number | null;
  windowHeight?: number | null;
  windowMaximized?: boolean;
  lastAutoScannedVersion?: string;
  gameProfiles: GameProfile[];
}

export interface TftAugmentChoice {
  catalogId?: string | null;
  name: string;
  description?: string | null;
  offsetSeconds: number;
  imageFile?: string | null;
  category?: 'economy' | 'item' | 'emblem' | 'combat' | string | null;
}

export interface TftReviewScope {
  includeAugments: boolean;
  includeShop: boolean;
  includeTraits: boolean;
}

export interface TftAugmentReviewProgress {
  clipId: string;
  phase: string;
  percent: number;
  stage?: string | null;
  completedRounds: number;
  totalRounds: number;
}

export interface TftPluginInstallProgress {
  phase: 'DownloadingModule' | 'VerifyingModule' | 'DownloadingCatalog' | 'DownloadingIcons' | 'Done' | string;
  percent: number;
  completedItems: number;
  totalItems: number;
}

export interface TftShopCard {
  slot: number;
  name: string;
  cost: number;
  purchased?: boolean;
  imageFile?: string | null;
}

export interface TftShopSnapshot {
  offsetSeconds: number;
  gold?: number | null;
  rollIndex: number;
  isFreeRoll: boolean;
  cards: TftShopCard[];
}

export interface TftStarHit {
  unitName: string;
  starLevel: number;
  cost: number;
  offsetSeconds: number;
  source: string;
  imageFile?: string | null;
}

export interface TftShopRound {
  stage: string;
  offsetSeconds: number;
  level?: number | null;
  startGold?: number | null;
  endGold?: number | null;
  rollCount: number;
  rollGoldSpent: number;
  totalGoldSpent: number;
  isRollDown: boolean;
  snapshots: TftShopSnapshot[];
  starHits: TftStarHit[];
  startLevel?: number | null;
  endLevel?: number | null;
  xpBuyCount?: number;
  xpGoldSpent?: number;
}

export interface TftShopEqualTierReference {
  expectedCopies: number;
  sameTierSlots: number;
  ordinaryChampionCount: number;
  catalogVersion: string;
}

export interface TftShopTwoStarReroll {
  firstObservedAtSeconds: number;
  startOffsetSeconds: number;
  stage?: string | null;
  confirmedRerolls: number;
  confirmedPaidRerolls: number;
  confirmedFreeRerolls: number;
  unknownPriceRerolls: number;
  unmatchedInputRerolls: number;
  confirmedPaidGold: number;
  sampledRerolls: number;
  sampledSlots: number;
  offeredCopies?: number | null;
  equalTierReference?: TftShopEqualTierReference | null;
}

export interface TftShopEarlierOffer {
  completeShopLevels?: readonly number[] | null;
  firstObservedAtSeconds: number;
  earlierConfirmedRerolls: number;
  earlierCompleteRerolls: number;
  earlierUnmatchedInputs: number;
  scope: 'continuous' | 'stitched' | 'segment';
  equalTierReference?: TftShopEqualTierReference | null;
}

export interface TftShopLuckTarget {
  championId: string;
  name: string;
  names?: Readonly<Record<string, string>> | null;
  cost: number;
  offeredCopies: number | null;
  acquiredCopies: number | null;
  expectedCopies: number | null;
  equalTierReference?: TftShopEqualTierReference | null;
  twoStarReroll?: TftShopTwoStarReroll | null;
  earlierOffer?: TftShopEarlierOffer | null;
  additionalVisibleCopies?: number | null;
}

export interface TftShopRerollPriceCoverage {
  confirmedPaidRerolls: number;
  confirmedFreeRerolls: number;
  unknownPriceRerolls: number;
  unmatchedInputRerolls: number;
  confirmedPaidGold: number;
}

export interface TftShopDraw {
  recoveredSlots?: number[] | null;
  gold?: number | null;
  passedSlots?: number[] | null;
  nextInput?: number | null;
  input: number;
  seen: number;
  stage: string;
  segment: number;
  level?: number | null;
  price?: number | null;
  slots: (string | null)[];
  source: string;
}

export interface TftWaveGoal {
  championId: string;
  stars: number;
  owned: number;
}

export interface TftShopLuck {
  draws?: TftShopDraw[] | null;
  completeShopLevels?: readonly number[] | null;
  earlierOfferStatus?: 'analyzed' | 'unsupportedRules' | 'editedClip' | null;
  priceCoverage?: TftShopRerollPriceCoverage | null;
  confirmedRerolls: number;
  confirmedFreeRerolls?: number | null;
  sampledRerolls: number;
  sampledSlots: number;
  baselineStatus: string;
  baselinePatch?: string | null;
  twoStarAnalysisVersion?: number | null;
  playedChampionIds?: readonly string[] | null;
  targets: readonly TftShopLuckTarget[];
}

export interface TftFinalTrait {
  apiName: string;
  name: string;
  count: number;
  activeStyle: number;
  nextBreakpoint?: number | null;
  description?: string | null;
  descriptionLocale?: string | null;
  descriptionSource?: string | null;
  descriptionVersion?: string | null;
  breakpoints?: number[] | null;
  offsetSeconds: number;
  source: 'left_bar' | 'deduced' | 'both' | string;
  iconFile?: string | null;
}

export interface TftLibraryTraits {
  traitsByClip: Record<string, TftFinalTrait[]>;
}

export type TftPluginStatus = 'checking' | 'ready' | 'missing' | 'unknown' | 'updateRequired' | 'uiUnknown';

export type TftReviewToolUpdateState = 'idle' | 'notInstalled' | 'checking' | 'upToDate' | 'available' | 'installing'
  | 'restartRequired' | 'hostUpdateRequired' | 'hostCompatible' | 'repairRequired' | 'waitingForIdle' | 'restartTftRequired' | 'captureUnavailable'
  | 'standardLaunchRequired' | 'unavailable' | 'updateRejected' | 'error';

export interface TftReviewToolUpdateStatus {
  state: TftReviewToolUpdateState;
  installedVersion: string | null;
  availableVersion: string | null;
  hostVersion?: string | null;
  compatibleHostVersion?: string | null;
  installedSource?: 'hostPinned' | 'signed' | null;
  independentUpdatesSupported?: boolean;
  releaseNotes?: string;
  installedReleaseNotes?: string;
}

export type TftCompProvider = 'chokomkp' | 'tftacademy';
export type TftCompSource = TftCompProvider | 'both';
export type TftCompTitleLanguage = 'auto' | 'zh' | 'en';
export type TftCompCatalogStatus = 'live' | 'cached' | 'stale' | 'unavailable' | 'notAnalyzed';
export interface TftCompProviderReview {
  provider: TftCompProvider;
  status: TftCompCatalogStatus;
  checkedAtUtc?: string | null;
  verifiedAtUtc?: string | null;
  match?: TftDetectedComp | null;
}

export interface TftDetectedComp {
  name: string;
  tier?: string | null;
  confidence: number;
  source: 'chokomkp' | 'tftacademy' | 'traits' | string;
  compId?: string | null;
  url?: string | null;
}

export interface TftAugmentReview {
  replayLosses?: { stage: string; offsetSeconds: number }[] | null;
  rescanFailed?: boolean;
  state: 'Queued' | 'Paused' | 'Ready' | 'Failed' | 'OcrUnavailable';
  rounds: {
    stage: string;
    offsetSeconds: number;
    slots: { slot: number; initial: TftAugmentChoice | null; replacements: TftAugmentChoice[] }[];
    selected: TftAugmentChoice | null;
  }[];
  shopRounds?: TftShopRound[] | null;
  shopLuck?: TftShopLuck | null;
  finalTraits?: TftFinalTrait[] | null;
  detectedComp?: TftDetectedComp | null;
  compCatalogProvider?: 'chokomkp' | 'tftacademy' | null;
  compCatalogStatus?: 'live' | 'cached' | 'stale' | 'unavailable' | null;
  compProviderReviews?: TftCompProviderReview[] | null;
}

export interface StorageMigrationProgress {
  phase: 'Scanning' | 'Moving' | 'UpdatingDatabase' | 'CleaningOldFolder' | 'Done' | string;
  percent: number;
  completedFiles: number;
  totalFiles: number;
  bytesCopied: number;
  totalBytes: number;
  currentFile?: string | null;
}

export interface StorageMigrationResult {
  success: boolean;
  errorMessage?: string | null;
  oldDirectory: string;
  newDirectory: string;
  movedFiles: number;
  skippedFiles: number;
  failedFiles: number;
  updatedClipRecords: number;
  updatedEditorSegments: number;
  oldFolderDeleted: boolean;
  oldFolderPreservedReason?: string | null;
}

export interface RecorderStatusSnapshot {
  state: RecorderState;
  activeGameId: string;
  activeGameName: string;
  recordingMode: RecordingMode;
  activeEncoder: string;
  pendingEncoder?: string | null;
  bufferDurationSeconds: number;
  matchElapsedSeconds: number;
  isManualRecording: boolean;
  isSavingReplay?: boolean;
  lastError?: string | null;
  ffmpegReady: boolean;
  ffmpegPath: string;
  availableEncoders: string[];
  webhookPort: number;
}

export interface AudioDeviceInfo {
  id: string;
  name: string;
  isDefault: boolean;
}

export interface MonitorInfo {
  index: number;
  name: string;
  width: number;
  height: number;
  isPrimary: boolean;
  deviceName?: string;
  modelName?: string;
}

export interface DownloadProgress {
  percent: number;
  bytesReceived: number;
  totalBytes?: number | null;
  statusText: string;
}

export interface DarktideDiagnosticEntry {
  timestampUtc: string;
  line: string;
  matchedRule: string;
  action: string;
}

export interface ReleaseChangelogEntry {
  tagName: string;
  version: string;
  name: string;
  body: string;
  htmlUrl: string;
  publishedAtUtc: string;
}

export interface DriveOption {
  root: string;
  label: string;
}

export interface DiscoveredGame {
  appId: string;
  name: string;
  gameId: string;
  platform: 'Steam' | 'Riot' | string;
  driveRoot: string;
  installDir: string;
  executablePath: string;
  processName: string;
  alreadyAdded: boolean;
}

export type DiscoveredSteamGame = DiscoveredGame;

export interface UpdateCheckResult {
  currentVersion: string;
  latestVersion: string;
  hasUpdate: boolean;
  releaseName: string;
  releaseNotes: string;
  releaseUrl: string;
  downloadUrl?: string | null;
  assetName?: string | null;
  assetSizeBytes: number;
  isInstallerAsset: boolean;
  isPatchAsset?: boolean;
  deltaManifestUrl?: string | null;
  deltaChangedFileCount?: number;
  checkedAtUtc: string;
  error?: string | null;
}

export interface BootstrapPayload {
  appVersion: string;
  previousInstalledVersion?: string;
  isLocalTestBuild?: boolean;
  settings: AppSettings;
  status: RecorderStatusSnapshot;
  mediaServerBaseUrl: string;
  monitors: MonitorInfo[];
  playbackDevices: AudioDeviceInfo[];
  recordingDevices: AudioDeviceInfo[];
  usedStorageBytes: number;
  darktideDiagnostics: DarktideDiagnosticEntry[];
  darktideLogsDir: string;
  darktideActiveLog?: string | null;
}

export interface ClipQueryFilter {
  gameId?: string;
  clipType?: ClipType | null;
  favoritesOnly?: boolean;
  trashOnly?: boolean;
  search?: string;
}

export interface EditorSegment {
  id: string;
  clipId: string;
  clipTitle: string;
  gameId: string;
  gameName: string;
  filePath: string;
  thumbnailPath: string;
  sourceDurationSeconds: number;
  trimStartSeconds: number;
  trimEndSeconds: number;
  volume: number;
}

export interface EditorProject {
  id: string;
  name: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  segments: EditorSegment[];
}

export interface MontageExportRequest {
  projectId?: string;
  outputTitle: string;
  segments: EditorSegment[];
  resolution: string;
  fps: number;
  targetSizeMb?: number;
}
