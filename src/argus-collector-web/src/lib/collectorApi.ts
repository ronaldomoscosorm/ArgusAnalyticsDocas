import { ApiError, apiGet, apiSend, apiUpload, buildUrl } from "@/lib/apiClient";
import type {
  AnalyticsFilters, AnalyticsReport, Camera, DetectionQualityReport, QualityFilters, CameraTest, ConfigurationImport, DockInfo, DockMapping, DockNotification, NotificationChannel, NotificationRecipient, OverlayOptions, OverlayOverview, OverlayRule, OverlayCounter, PlateDockLink, PlateReadFilters, PlateReadPage, RecordingOverview, RecordingTriggerOptions, DockPhotoOptions, PhotoOverview, StayPhotoFilters, StayPhotoPage, StayDecisionAction, StaySwapAction, StayPhotoSetView, ReplicationStatus, ShiftConfigVersion, ShiftConfigView, ShiftDefinition, ShiftOverride, SignalOptions, SignalOverview, DockStayFilters, DockStayReport, KnownScenario, EventDeclarationSet, EventDiscoveryResult, TopicFilterCheck, EventFilters, ExportFormat, ExportSummary, Health, Incident, MetadataEvent, Page,
  RetentionPreview, Segment, Session, StartSessionRequest, Storage, XmlImport,
} from "@/lib/types";

const data = async <T,>(p: Promise<{ data: T | null }>) => (await p).data as T;

/** Chamadas à API local do coletor. */
export const collectorApi = {
  health: () => data(apiGet<Health>("/api/diagnostics/health")),
  storage: () => data(apiGet<Storage>("/api/diagnostics/storage")),

  cameras: () => data(apiGet<Camera[]>("/api/cameras")),
  createCamera: (body: { name: string; host: string; rtspPort: number; httpsPort: number; kind: "Camera" | "Signal" }) =>
    data(apiSend<Camera>("POST", "/api/cameras", body)),
  setCameraKind: (id: number, kind: "Camera" | "Signal") => apiSend<Camera>("PUT", `/api/cameras/${id}/kind`, { kind }),
  setCredential: (id: number, body: { userName: string; password: string }) =>
    data(apiSend<Camera>("PUT", `/api/cameras/${id}/credential`, body)),
  configureTls: (id: number, body: { trustedCertificatePem: string | null; removeTrustedCertificate: boolean; ignoreCertificateValidation: boolean }) =>
    data(apiSend<Camera>("PUT", `/api/cameras/${id}/tls`, body)),
  discoverEvents: (id: number) => data(apiSend<EventDiscoveryResult>("POST", `/api/cameras/${id}/event-declarations/discover`)),
  eventDeclarations: (id: number) =>
    apiGet<EventDeclarationSet>(`/api/cameras/${id}/event-declarations`).then((r) => r.data ?? null).catch((e) => {
      if (e instanceof ApiError && e.status === 404) return null;
      throw e;
    }),
  eventDeclarationsRawUrl: (id: number, snapshotId: number) => buildUrl(`/api/cameras/${id}/event-declarations/${snapshotId}/raw`),
  checkTopics: (id: number, filters: string[]) => data(apiSend<TopicFilterCheck>("POST", `/api/cameras/${id}/event-topics/check`, { filters })),
  dockMappings: (cameraId?: number) => data(apiGet<DockMapping[]>("/api/dock-mappings", { cameraId })),
  cameraScenarios: (cameraId: number) => data(apiGet<KnownScenario[]>(`/api/cameras/${cameraId}/scenarios`)),
  createDockMapping: (body: { cameraId: number; scenarioKey: string; dockCode: string; validFrom?: string; validTo?: string }) =>
    data(apiSend<DockMapping>("POST", "/api/dock-mappings", body)),
  endDockMapping: (id: number, validTo?: string) => data(apiSend<DockMapping>("POST", `/api/dock-mappings/${id}/end`, { validTo })),
  docks: () => data(apiGet<DockInfo[]>("/api/docks")),
  setDockEnabled: (dockCode: string, enabled: boolean) => data(apiSend<DockInfo>("PUT", `/api/docks/${encodeURIComponent(dockCode)}/enabled`, { enabled })),
  deleteDockMapping: (id: number) => data(apiSend<{ id: number }>("DELETE", `/api/dock-mappings/${id}`)),
  dockStays: (filters: DockStayFilters) => data(apiGet<DockStayReport>("/api/dock-stays", filters)),
  dockStaysCsvUrl: (filters: DockStayFilters) => buildUrl("/api/dock-stays/export/csv", filters),
  analytics: (filters: AnalyticsFilters) => data(apiGet<AnalyticsReport>("/api/analytics", filters)),
  notificationChannel: () => data(apiGet<NotificationChannel>("/api/notifications/channel")),
  updateNotificationChannel: (body: { enabled: boolean; senderAddress: string; connectionString?: string; removeConnectionString?: boolean }) =>
    data(apiSend<NotificationChannel>("PUT", "/api/notifications/channel", body)),
  sendTestEmail: (to: string) => data(apiSend<{ messageId: string | null }>("POST", "/api/notifications/test", { to })),
  notificationRecipients: () => data(apiGet<NotificationRecipient[]>("/api/notifications/recipients")),
  addNotificationRecipient: (body: { dockCode?: string; address: string }) => data(apiSend<NotificationRecipient>("POST", "/api/notifications/recipients", body)),
  deleteNotificationRecipient: (id: number) => data(apiSend<{ id: number }>("DELETE", `/api/notifications/recipients/${id}`)),
  notifications: () => data(apiGet<DockNotification[]>("/api/notifications", { limit: 200 })),
  overlays: () => data(apiGet<OverlayOverview>("/api/overlays")),
  updateOverlays: (body: { enabled: boolean; resetTime: string }) => apiSend<OverlayOverview>("PUT", "/api/overlays", body),
  resetOverlays: () => apiSend<OverlayOverview>("POST", "/api/overlays/reset"),
  overlayRules: (cameraId: number) => data(apiGet<OverlayRule[]>(`/api/overlays/cameras/${cameraId}/rules`)),
  updateCameraOverlay: (cameraId: number, body: OverlayOptions & { counters: Pick<OverlayCounter, "device" | "scenarioKey" | "direction">[] }) =>
    apiSend<OverlayOverview>("PUT", `/api/overlays/cameras/${cameraId}`, body),
  updateSummaryOverlay: (body: Omit<OverlayOptions, "enabled"> & { cameraId: number | null }) => apiSend<OverlayOverview>("PUT", "/api/overlays/summary", body),
  testOverlay: (cameraId: number) => apiSend<string>("POST", `/api/overlays/cameras/${cameraId}/test`),

  recording: () => data(apiGet<RecordingOverview>("/api/recording")),
  updateRecording: ({ dockCode, ...body }: RecordingTriggerOptions & { dockCode: string }) =>
    data(apiSend<RecordingOverview>("PUT", `/api/recording/docks/${encodeURIComponent(dockCode)}`, body)),
  removeRecording: (dockCode: string) => data(apiSend<RecordingOverview>("DELETE", `/api/recording/docks/${encodeURIComponent(dockCode)}`)),
  testRecording: (dockCode: string) => data(apiSend<RecordingOverview>("POST", `/api/recording/docks/${encodeURIComponent(dockCode)}/test`)),
  photos: () => data(apiGet<PhotoOverview>("/api/photos")),
  updatePhotos: ({ dockCode, region, ...body }: DockPhotoOptions & { dockCode: string }) =>
    data(apiSend<PhotoOverview>("PUT", `/api/photos/docks/${encodeURIComponent(dockCode)}`, {
      ...body, regionX: region?.x ?? null, regionY: region?.y ?? null, regionWidth: region?.width ?? null, regionHeight: region?.height ?? null,
    })),
  decideStay: ({ setId, action }: { setId: number; action: StayDecisionAction }) =>
    data(apiSend<StayPhotoSetView>("POST", `/api/photos/stays/${setId}/decision`, { action })),
  decideSwap: ({ setId, swapId, action }: { setId: number; swapId: number; action: StaySwapAction }) =>
    data(apiSend<StayPhotoSetView>("POST", `/api/photos/stays/${setId}/swaps/${swapId}/decision`, { action })),
  removePhotos: (dockCode: string) => data(apiSend<PhotoOverview>("DELETE", `/api/photos/docks/${encodeURIComponent(dockCode)}`)),
  setPhotoAiKey: (apiKey: string) => data(apiSend<PhotoOverview>("PUT", "/api/photos/ai/key", { apiKey })),
  removePhotoAiKey: () => data(apiSend<PhotoOverview>("DELETE", "/api/photos/ai/key")),
  stayPhotos: (filters: StayPhotoFilters) => data(apiGet<StayPhotoPage>("/api/photos/stays", filters)),
  photoUrl: (photoId: number) => buildUrl(`/api/photos/${photoId}`),
  /** Foto de teste (JPEG, não guardada); devolve um endereço local para exibir e liberar depois. */
  testPhoto: async (dockCode: string): Promise<string> => {
    let res: Response;
    try {
      res = await fetch(buildUrl(`/api/photos/docks/${encodeURIComponent(dockCode)}/test`), { method: "POST" });
    } catch {
      throw new ApiError("Serviço do coletor inacessível. Verifique se o serviço Windows está em execução.", 0);
    }
    if (!res.ok || !(res.headers.get("Content-Type") ?? "").startsWith("image/")) {
      const body = await res.json().catch(() => null) as { message?: string } | null;
      throw new ApiError(body?.message || `Falha ao tirar a foto (HTTP ${res.status}).`, res.status);
    }
    return URL.createObjectURL(await res.blob());
  },
  signals: () => data(apiGet<SignalOverview>("/api/signals")),
  updateSignal: (dockCode: string, body: SignalOptions) => apiSend<SignalOverview>("PUT", `/api/signals/docks/${encodeURIComponent(dockCode)}`, body),
  removeSignal: (dockCode: string) => apiSend<SignalOverview>("DELETE", `/api/signals/docks/${encodeURIComponent(dockCode)}`),
  signalProfiles: (cameraId: number) => data(apiGet<string[]>(`/api/signals/devices/${cameraId}/profiles`)),
  startSignalDemo: (dockCode: string) => apiSend<SignalOverview>("POST", `/api/signals/docks/${encodeURIComponent(dockCode)}/demo`),
  stopSignalDemo: (dockCode: string) => apiSend<SignalOverview>("DELETE", `/api/signals/docks/${encodeURIComponent(dockCode)}/demo`),
  testSignal: (dockCode: string) => apiSend<string>("POST", `/api/signals/docks/${encodeURIComponent(dockCode)}/test`),
  quality: (filters: QualityFilters) => data(apiGet<DetectionQualityReport>("/api/quality", filters)),
  shifts: (days = 14) => data(apiGet<ShiftConfigView>("/api/shifts", { days })),
  saveShiftVersion: ({ validFrom, shifts }: { validFrom: string; shifts: ShiftDefinition[] }) =>
    data(apiSend<ShiftConfigVersion>("PUT", `/api/shifts/versions/${validFrom}`, { shifts })),
  deleteShiftVersion: (validFrom: string) => data(apiSend<{ validFrom: string }>("DELETE", `/api/shifts/versions/${validFrom}`)),
  saveShiftOverride: ({ shiftDate, shiftCode, teams, note }: { shiftDate: string; shiftCode: string; teams: string[]; note?: string }) =>
    data(apiSend<ShiftOverride>("PUT", `/api/shifts/overrides/${shiftDate}/${encodeURIComponent(shiftCode)}`, { teams, note })),
  deleteShiftOverride: ({ shiftDate, shiftCode }: { shiftDate: string; shiftCode: string }) =>
    data(apiSend<{ shiftDate: string }>("DELETE", `/api/shifts/overrides/${shiftDate}/${encodeURIComponent(shiftCode)}`)),
  plateReads: (filters: PlateReadFilters) => data(apiGet<PlateReadPage>("/api/plates/reads", filters)),
  plateLinks: () => data(apiGet<PlateDockLink[]>("/api/plates/links")),
  plateAreas: (cameraId: number) => data(apiGet<string[]>(`/api/cameras/${cameraId}/plate-areas`)),
  createPlateLink: (body: { cameraId: number; area?: string; dockCode: string; startCapture: boolean; validFrom?: string }) =>
    data(apiSend<PlateDockLink>("POST", "/api/plates/links", body)),
  setPlateLinkStartCapture: (id: number, startCapture: boolean) =>
    data(apiSend<PlateDockLink>("PUT", `/api/plates/links/${id}/start-capture`, { startCapture })),
  endPlateLink: (id: number) => data(apiSend<PlateDockLink>("POST", `/api/plates/links/${id}/end`, {})),
  deletePlateLink: (id: number) => data(apiSend<{ id: number }>("DELETE", `/api/plates/links/${id}`)),
  backfillPlates: () => data(apiSend<{ created: number }>("POST", "/api/plates/backfill", {})),
  replication: () => data(apiGet<ReplicationStatus>("/api/replication")),
  updateReplication: (body: { enabled: boolean; connectionString?: string; rootCertificatePem?: string; removeConnectionString?: boolean }) =>
    data(apiSend<ReplicationStatus>("PUT", "/api/replication", body)),
  testReplication: () => apiSend<{ success: boolean; message: string; serverVersion: string | null }>("POST", "/api/replication/test"),
  runReplication: () => apiSend<ReplicationStatus>("POST", "/api/replication/run"),
  testCamera: (id: number) => data(apiSend<CameraTest>("POST", `/api/cameras/${id}/test`)),

  sessions: () => data(apiGet<Session[]>("/api/sessions")),
  session: (id: number) => data(apiGet<Session>(`/api/sessions/${id}`)),
  startSession: (body: StartSessionRequest) => data(apiSend<Session>("POST", "/api/sessions", body)),
  stopSession: (id: number) => data(apiSend<Session>("POST", `/api/sessions/${id}/stop`)),
  segments: (id: number) => data(apiGet<Segment[]>(`/api/sessions/${id}/segments`)),
  incidents: (id: number) => data(apiGet<Incident[]>(`/api/sessions/${id}/incidents`)),
  retentionPreview: (id: number, retentionDays: number | null) =>
    data(apiGet<RetentionPreview>(`/api/sessions/${id}/retention-preview`,
      retentionDays === null ? { noAutomaticDeletion: true } : { retentionDays })),
  changeRetention: (id: number, retentionDays: number | null, confirmedAffectedMessages?: number) =>
    data(apiSend<RetentionPreview>("PUT", `/api/sessions/${id}/retention`, {
      retentionDays: retentionDays ?? undefined,
      noAutomaticDeletion: retentionDays === null,
      confirmedAffectedMessages,
    })),

  events: (filters: EventFilters) => data(apiGet<Page<MetadataEvent>>("/api/events", filters)),
  rawUrl: (rawMessageId: number) => buildUrl(`/api/events/raw/${rawMessageId}`),
  exportSummary: (filters: EventFilters) => data(apiGet<ExportSummary>("/api/events/export/summary", filters)),
  exportUrl: (format: ExportFormat, filters: EventFilters) => buildUrl(`/api/events/export/${format}`, filters),

  importXml: (file: File, cameraId?: number) => data(apiUpload<XmlImport>("/api/imports/xml", form(file, cameraId))),
  importConfiguration: (file: File, cameraId?: number) =>
    data(apiUpload<ConfigurationImport>("/api/imports/configuration", form(file, cameraId))),
};

const form = (file: File, cameraId?: number) => {
  const f = new FormData();
  f.append("file", file);
  if (cameraId) f.append("cameraId", String(cameraId));
  return f;
};
