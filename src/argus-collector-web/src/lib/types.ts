/** Tipos espelhando os DTOs da API do coletor. Datas chegam em UTC (ISO 8601). */

export type TestStepStatus = "NotTested" | "Ok" | "Failed" | "Ignored";
export type DurationMode = "Duration" | "UntilTime" | "Continuous";
export type SessionState = "Scheduled" | "Running" | "Completed" | "Stopped" | "Interrupted" | "Failed";
export type CaptureHealth = "Healthy" | "Degraded" | "Failed";
export type PropertyOperation = "Absent" | "Initialized" | "Changed" | "Deleted" | "Unknown";
export type TimeBasis = "Received" | "Camera";

export type DeviceKind = "Camera" | "Signal";
export type Camera = {
  id: number;
  name: string;
  host: string;
  rtspPort: number;
  httpsPort: number;
  kind: DeviceKind;
  hasTrustedCertificate: boolean;
  trustedCertificateFingerprint: string | null;
  ignoreCertificateValidation: boolean;
  credentialUserName: string | null;
  createdAtUtc: string;
  lastConfirmedContactUtc: string | null;
};

export type PresentedCertificate = {
  subject: string;
  issuer: string;
  notBeforeUtc: string;
  notAfterUtc: string;
  sha256Fingerprint: string;
  subjectAlternativeNames: string[];
  validationErrors: string[];
  pem: string;
};

export type RtspTest = {
  uri: string;
  network: TestStepStatus;
  authentication: TestStepStatus;
  metadataTrack: TestStepStatus;
  message: string;
  tracks: string[];
};

export type HttpsTest = {
  url: string;
  network: TestStepStatus;
  certificate: TestStepStatus;
  authentication: TestStepStatus;
  api: TestStepStatus;
  message: string;
  presentedCertificate: PresentedCertificate | null;
  model: string | null;
  firmware: string | null;
  apis: string[];
};

export type CameraTest = { rtsp: RtspTest; https: HttpsTest };

export type CaptureOptions = {
  includeEvents: boolean;
  includeAnalyticsPolygon: boolean;
  eventTopics: string[];
  allTopics: boolean;
  includeXInternalData: boolean;
};

export type LiveStatus = {
  connected: boolean;
  connectedSinceUtc: string | null;
  lastVerifiedAtUtc: string | null;
  lastDocumentAtUtc: string | null;
  queueDepth: number;
  lastError: string | null;
  nextRetryAtUtc: string | null;
};

export type Session = {
  id: number;
  cameraId: number;
  cameraName: string | null;
  profile: string;
  options: CaptureOptions;
  durationMode: DurationMode;
  createdAtUtc: string;
  startedAtUtc: string | null;
  endsAtUtc: string | null;
  remainingSeconds: number | null;
  finishedAtUtc: string | null;
  stopRequestedAtUtc: string | null;
  retentionDays: number | null;
  state: SessionState;
  stateReason: string | null;
  health: CaptureHealth;
  healthMessage: string | null;
  messagesReceived: number;
  messagesPersisted: number;
  eventsNormalized: number;
  parseFailures: number;
  messagesExcluded: number;
  messagesLost: number;
  reconnections: number;
  live: LiveStatus | null;
};

export type StartSessionRequest = {
  cameraId: number;
  profile: string;
  durationMode: DurationMode;
  durationMinutes?: number;
  until?: string;
  retentionDays?: number;
  noAutomaticDeletion: boolean;
  includeAnalyticsPolygon: boolean;
  eventTopics: string[];
  includeXInternalData: boolean;
};

export type Segment = {
  id: number;
  connectedAtUtc: string;
  disconnectedAtUtc: string | null;
  disconnectReason: string | null;
  lastVerifiedAtUtc: string | null;
};

export type Incident = {
  id: number;
  type: string;
  connectionSegmentId: number | null;
  startedAtUtc: string;
  endedAtUtc: string | null;
  reason: string | null;
  affectedRecords: number | null;
};

export type RetentionPreview = {
  sessionId: number;
  currentRetentionDays: number | null;
  retentionDays: number | null;
  isReduction: boolean;
  cutoffUtc: string | null;
  affectedMessages: number;
  affectedEvents: number;
  affectedBytes: number;
};

export type EventItem = {
  group: "Source" | "Key" | "Data";
  ordinal: number;
  name: string;
  value: string | null;
  isElementItem: boolean;
};

export type MetadataEvent = {
  id: number;
  rawMessageId: number;
  notificationIndex: number;
  kind: "Notification" | "SceneFrame";
  cameraId: number | null;
  sessionId: number | null;
  receivedAtUtc: string;
  cameraTimeRaw: string | null;
  cameraTimeUtc: string | null;
  topicRaw: string | null;
  topic: string | null;
  producerReference: string | null;
  operationRaw: string | null;
  operation: PropertyOperation;
  analyticsDevice: number | null;
  scenarioKey: string | null;
  analyticsEventType: string | null;
  dockCode: string | null;
  items: EventItem[];
};

export type Page<T> = { items: T[]; total: number; page: number; pageSize: number };

export type EventFilters = {
  sessionId?: number;
  cameraId?: number;
  scenario?: string;
  topic?: string;
  operation?: PropertyOperation;
  from?: string;
  to?: string;
  timeBasis?: TimeBasis;
  page?: number;
  pageSize?: number;
};

export type ExportSummary = { events: number; rawMessages: number; rawPayloadBytes: number; rawSelectedByEvents: boolean };
export type ExportFormat = "jsonl" | "csv" | "raw-zip";

export type Health = {
  version: string;
  utcNow: string;
  databaseOk: boolean;
  runningSessions: number;
  connectedSessions: number;
  degradedSessions: number;
};

export type RetentionRun = {
  startedAtUtc: string;
  finishedAtUtc: string;
  sessionsEvaluated: number;
  messagesDeleted: number;
  eventsDeleted: number;
  bytesDeleted: number;
  error: string | null;
};

export type Storage = {
  databasePath: string;
  databaseBytes: number;
  walBytes: number;
  freeDiskBytes: number | null;
  rawMessages: number;
  payloadBytes: number;
  metadataEvents: number;
  lastRetentionRun: RetentionRun | null;
};

export type XmlImport = {
  importedFileId: number;
  rawMessageId: number;
  alreadyImported: boolean;
  sha256: string;
  notifications: number;
  sceneFrames: number;
  parseSucceeded: boolean;
  parseError: string | null;
};

export type ConfigurationImport = { snapshotId: number; isNewVersion: boolean; sha256: string; apiVersion: string | null };

export type DeclaredValue = { value: string; userString: string | null };
export type DeclaredItem = { name: string; type: string | null; niceName: string | null; isPropertyState: boolean; values: DeclaredValue[] };
export type EventDeclaration = {
  topic: string;
  filterExpression: string | null;
  niceName: string | null;
  isProperty: boolean;
  source: DeclaredItem[];
  key: DeclaredItem[];
  data: DeclaredItem[];
};
export type EventDeclarationSet = {
  snapshotId: number;
  cameraId: number;
  discoveredAtUtc: string;
  lastConfirmedAtUtc: string;
  sha256: string;
  declarations: EventDeclaration[];
};
export type DiscoveryOutcome = "Ok" | "NetworkFailure" | "CertificateRejected" | "AuthenticationFailure" | "ApiNotSupported" | "InvalidResponse";
export type EventDiscoveryResult = {
  outcome: DiscoveryOutcome;
  message: string;
  isNewVersion: boolean;
  declarations: EventDeclarationSet | null;
  presentedCertificate: PresentedCertificate | null;
};
export type TopicFilterResult = { input: string; normalized: string | null; error: string | null; matchedTopics: string[] };
export type TopicFilterCheck = { snapshotId: number | null; discoveredAtUtc: string | null; filters: TopicFilterResult[] };

export type DockMapping = { id: number; cameraId: number; scenarioKey: string; dockCode: string; validFromUtc: string; validToUtc: string | null; active: boolean };
export type DockInfo = { dockCode: string; enabled: boolean; activeMappings: number; scenarios: string[]; updatedAtUtc: string | null };
export type KnownScenario = { scenarioKey: string; declaredNames: string[]; eventCount: number; lastSeenUtc: string | null; mappable: boolean; currentDockCode: string | null; scenarioType: string | null };

export type DockStayEnd = "Closed" | "Open" | "Interrupted";
export type DockStay = {
  cameraId: number; dockCode: string; startUtc: string; endUtc: string; durationSeconds: number; level: string | null;
  end: DockStayEnd; startUncertain: boolean; dropsMerged: number; longestDropSeconds: number;
  /** Placa lida na doca (License Plate Verifier); nula sem leitura. */
  plate?: string | null; plateReadAtUtc?: string | null; distinctPlates?: number;
};
export type DockStaySummary = {
  cameraId: number; dockCode: string; scenarios: string[]; countSamples: number; ignoredSamples: number; stays: number;
  discarded: number; occupiedSeconds: number; firstDataUtc: string | null; lastDataUtc: string | null;
};
export type DockStayReport = {
  fromUtc: string; toUtc: string; docks: DockStaySummary[]; stays: DockStay[];
  parameters: { gapToleranceSeconds: number; minimumDurationSeconds: number; maxSilenceSeconds: number; countItemName: string; levels: { name: string; fromSeconds: number }[] };
};
export type PlateRead = {
  id: number; cameraId: number | null; cameraName: string | null; timeUtc: string; plate: string; eventType: string | null; country: string | null;
  region: string | null; area: string | null; direction: string | null; listName: string | null; confidence: number | null; vehicleId: string | null;
  dockCode: string | null; topic: string | null;
};
export type PlateReadPage = { total: number; reads: PlateRead[] };
export type PlateReadFilters = { from?: string; to?: string; cameraId?: number; dockCode?: string; plate?: string; linked?: boolean; limit?: number };
export type PlateDockLink = {
  id: number; cameraId: number; area: string | null; dockCode: string; startCapture: boolean; validFromUtc: string; validToUtc: string | null; active: boolean;
};

export type QualitySeverity = "Ok" | "Warning" | "Alert";
export type QualityFinding = { code: string; severity: QualitySeverity; message: string; suggestion: string };
export type DockQuality = {
  cameraId: number; dockCode: string; stays: number; occupiedSeconds: number; drops: number; dropsPerHour: number; longestDropSeconds: number;
  zeroSecondsInStays: number; overCountSeconds: number; maxCount: number; shortOccupancies: number; interrupted: number;
  splits: { endUtc: string; nextStartUtc: string; gapSeconds: number }[]; countSamples: number; lastDataUtc: string | null;
  severity: QualitySeverity; findings: QualityFinding[];
};
export type DetectionQualityReport = {
  fromUtc: string; toUtc: string; gapToleranceSeconds: number; minimumDurationSeconds: number; severity: QualitySeverity; docks: DockQuality[];
};
export type QualityFilters = { from?: string; to?: string; dockCode?: string };

export type DockStayFilters = { cameraId?: number; dockCode?: string; from?: string; to?: string; gapToleranceSeconds?: number; minimumDurationSeconds?: number };

export type NotificationChannel = {
  enabled: boolean; senderAddress: string; hasConnectionString: boolean; endpointHost: string | null; enabledSinceUtc: string | null; updatedAtUtc: string | null;
};
export type NotificationRecipient = { id: number; dockCode: string | null; address: string };
export type NotificationStatus = "Pending" | "Sent" | "Failed" | "NoRecipients";
export type DockNotification = {
  id: number; cameraId: number; dockCode: string; stayStartUtc: string; level: string; reachedLevel: string | null; triggeredAtUtc: string;
  durationSeconds: number; status: NotificationStatus; attempts: number; sentAtUtc: string | null; recipients: string | null; lastError: string | null;
};

export type ReplicationStatus = {
  enabled: boolean; hasConnectionString: boolean; target: string | null; hasRootCertificate: boolean; collectorId: string | null;
  eventsReplicated: number; pendingEvents: number; lastSuccessUtc: string | null; lastAttemptUtc: string | null; lastError: string | null; updatedAtUtc: string | null;
};

export type AnalyticsRuleKind = "Counting" | "Occupancy" | "State" | "Event";

export type AnalyticsFilters = { cameraId?: number; from?: string; to?: string; includeSystemEvents?: boolean };

/** Regra de analítico; `value` é cruzamentos, pico de ocupação, ativações ou ocorrências, conforme `kind`. */
export type AnalyticsRule = {
  id: string;
  cameraId: number | null;
  device: number | null;
  scenarioKey: string | null;
  name: string | null;
  scenarioType: string | null;
  topic: string;
  kind: AnalyticsRuleKind;
  direction: "None" | "In" | "Out";
  events: number;
  firstEventUtc: string;
  lastEventUtc: string;
  value: number;
  classes: Record<string, number>;
  counting: { sinceUtc: string; fromIntervals: boolean; withoutEvent: number; unplaced: number; intervalsChecked: number; intervalsDiverging: number } | null;
  currentOccupancy: number | null;
  activeSeconds: number | null;
  activeSinceUtc: string | null;
  interrupted: number;
  alerts: number;
  buckets: { startUtc: string; value: number }[];
};

export type AnalyticsReport = {
  fromUtc: string;
  toUtc: string;
  bucketHours: number;
  flow: { entries: number; exits: number; balance: number } | null;
  rules: AnalyticsRule[];
};

export type CountingDirection = "None" | "In" | "Out";
export type OverlayOptions = {
  enabled: boolean; template: string; position: string; fontSize: number | null; textColor: string; backgroundColor: string; firstSlot: number;
};
export type OverlayView = {
  options: OverlayOptions; state: "Disabled" | "Pending" | "Updated" | "Failed"; text: string | null;
  lastSuccessUtc: string | null; lastError: string | null; nextAttemptUtc: string | null;
};
export type OverlayCounter = { device: number; scenarioKey: string; direction: CountingDirection; count: number; lastCrossingUtc: string | null };
export type OverlayRule = { device: number; scenarioKey: string; name: string | null; lastSeenUtc: string | null; scenarioType: string | null; countable: boolean; suggestedDirection: CountingDirection };
export type OverlayCamera = {
  cameraId: number; name: string; online: boolean; entries: number; exits: number; total: number; counters: OverlayCounter[]; overlay: OverlayView;
};
export type OverlayOverview = {
  enabled: boolean; resetTime: string; periodStartUtc: string; entries: number; exits: number; total: number;
  cameras: OverlayCamera[]; summaryCameraId: number | null; summary: OverlayView; docks: string[];
};

export type SignalOptions = {
  cameraId: number; enabled: boolean; freeProfile: string; noDataProfile: string | null; levelProfiles: Record<string, string>;
};
export type DockSignalView = {
  dockCode: string; situation: string; options: SignalOptions | null; deviceName: string | null; desiredProfile: string | null;
  appliedProfile: string | null; appliedAtUtc: string | null; state: "Disabled" | "Pending" | "Updated" | "Failed"; lastError: string | null; nextAttemptUtc: string | null;
  demo: SignalDemo | null;
};
export type SignalDemo = { profile: string; step: number; steps: number; profiles: string[]; endsAtUtc: string };
export type SignalDevice = { cameraId: number; name: string; host: string };
export type SignalOverview = { docks: DockSignalView[]; devices: SignalDevice[]; levels: string[] };

/** Só câmeras de coleta; sinalizadores ficam de fora das listas de câmeras. */
export const onlyCameras = (list: Camera[]) => list.filter((c) => c.kind !== "Signal");

/** Turnos e turmas (configuração guardada no Supabase). */
export type ShiftMode = "Alternate" | "Together" | "Manual";
export type ShiftDefinition = {
  code: string; name: string; start: string; teams: string[]; mode: ShiftMode; referenceDate: string | null; daysPerTeam: number;
};
export type ShiftConfigVersion = { validFrom: string; config: { shifts: ShiftDefinition[] }; updatedAtUtc: string };
export type ShiftOverride = { shiftDate: string; shiftCode: string; teams: string[]; note: string | null; updatedAtUtc: string };
export type ShiftLogEntry = { changedAtUtc: string; action: string; detail: string };
export type ShiftAssignment = {
  shiftDate: string; shiftCode: string; shiftName: string; start: string; end: string; teams: string[]; overridden: boolean;
};
export type ShiftConfigView = {
  available: boolean; reason: string | null; versions: ShiftConfigVersion[]; overrides: ShiftOverride[]; log: ShiftLogEntry[]; preview: ShiftAssignment[];
};

/** Sinal de gravação das docas (entrada virtual da câmera). */
export type RecordingTriggerOptions = { cameraId: number; port: number; enabled: boolean };
export type RecordingTriggerState = "Disabled" | "Idle" | "Active" | "Failed";
export type DockRecordingView = {
  dockCode: string; situation: string; occupied: boolean; options: RecordingTriggerOptions | null; cameraName: string | null;
  state: RecordingTriggerState; activeSinceUtc: string | null; lastSentUtc: string | null; lastError: string | null; nextAttemptUtc: string | null;
  testUntilUtc: string | null;
};
export type RecordingOverview = {
  docks: DockRecordingView[]; cameras: { cameraId: number; name: string; host: string }[]; holdSeconds: number; refreshIntervalSeconds: number; testSeconds: number;
};

/** Fotos de conferência das permanências. */
export type PhotoRegion = { x: number; y: number; width: number; height: number };
export type DockPhotoOptions = { cameraId: number; enabled: boolean; region: PhotoRegion | null; autoJoin: boolean; autoJoinThreshold: number; liveCheck: boolean; aiCheck: boolean; cloudUpload: boolean };
export type DockPhotoState = "Disabled" | "Idle" | "Capturing" | "Failed";
export type DockPhotoView = {
  dockCode: string; situation: string; occupied: boolean; options: DockPhotoOptions | null; cameraName: string | null; state: DockPhotoState;
  currentStayStartUtc: string | null; currentPhotos: number; lastCaptureUtc: string | null; lastError: string | null; nextAttemptUtc: string | null;
};
export type PhotoOverview = {
  docks: DockPhotoView[]; cameras: { cameraId: number; name: string; host: string }[]; captureIntervalSeconds: number; retentionDays: number;
  storedPhotos: number; storedBytes: number; similarityThreshold: number; defaultRegion: PhotoRegion; ai: PhotoAiView;
  upload: { pending: number; lastUploadUtc: string | null; lastError: string | null };
};
/** Consulta ao Claude nas dúvidas. */
export type PhotoAiView = { hasKey: boolean; model: string; callsToday: number; maxCallsPerDay: number; lastAnswerUtc: string | null; lastError: string | null };
export type PhotoAiVerdict = "Uncertain" | "SameTruck" | "DifferentTruck" | "EmptyBay" | "TruckInBay";
export type StayPhotoKind = "Pending" | "Entry" | "Exit" | "Suspect" | "Leaving" | "Parked" | "Arriving" | "LastSeen";
export type StayPhotoView = { id: number; kind: StayPhotoKind; capturedAtUtc: string; note: string | null; bytes: number };
export type StayDecision = "None" | "Joined" | "KeptSeparate" | "StartAdjusted" | "KeptStart";
export type StayDecisionAction = "Join" | "KeepSeparate" | "AdjustStart" | "KeepStart" | "Undo";
export type StaySwapAction = "Split" | "Keep" | "Undo";
export type StaySwapView = {
  id: number; fromUtc: string; toUtc: string; gapSeconds: number; colorScore: number | null; beforePhotoId: number | null; afterPhotoId: number | null;
  state: "Open" | "Split" | "Kept"; automatic: boolean; decidedAtUtc: string | null; pending: boolean; error: string | null;
  aiVerdict: PhotoAiVerdict | null; aiReason: string | null;
};
export type StayPhotoSetView = {
  id: number; dockCode: string; stayStartUtc: string; stayEndUtc: string | null; durationSeconds: number | null; level: string | null;
  suspect: boolean; reasons: string[]; finalized: boolean; photos: StayPhotoView[];
  sameTruckScore: number | null; sameTruckPhotoId: number | null; previousEndUtc: string | null;
  alreadySinceUtc: string | null; alreadyScore: number | null; alreadyPhotoId: number | null;
  decision: StayDecision; decisionAutomatic: boolean; decidedAtUtc: string | null; decisionPending: boolean; decisionError: string | null; canJoin: boolean;
  aiVerdict: PhotoAiVerdict | null; aiReason: string | null; swaps: StaySwapView[];
};
export type StayPhotoFilter = "marked" | "suspect" | "same" | "already" | "decided" | "all";
export type StayPhotoPage = { items: StayPhotoSetView[]; total: number; page: number; pageSize: number };
export type StayPhotoFilters = { dock?: string; filter?: StayPhotoFilter; page?: number; pageSize?: number };
