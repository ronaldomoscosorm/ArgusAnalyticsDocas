import { useState } from "react";
import { Link, useParams } from "react-router-dom";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { ArrowLeft, Loader2, Square } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { RadioGroup, RadioGroupItem } from "@/components/ui/radio-group";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ErrorAlert, Loading, PageHeader, Stat } from "@/components/common/Feedback";
import { ConnectionBadge, HealthBadge, SessionStateBadge } from "@/components/common/StatusBadges";
import { EventTable } from "@/components/events/EventTable";
import { ApiError } from "@/lib/apiClient";
import { collectorApi } from "@/lib/collectorApi";
import { formatBytes, formatDuration, formatNumber, formatUtcBR, secondsSince } from "@/lib/dateBR";
import type { RetentionPreview, Session } from "@/lib/types";

const incidentLabel: Record<string, string> = {
  NetworkFailure: "Falha de rede",
  AuthenticationFailure: "Credencial inválida",
  CertificateRejected: "Certificado rejeitado",
  ApiNotSupported: "Não suportado pela câmera",
  InvalidXml: "XML inválido",
  StorageUnavailable: "Armazenamento indisponível",
  QueueOverflow: "Fila cheia",
  HostSuspended: "Computador suspenso",
  ServiceRestart: "Serviço reiniciado",
};

const RetentionCard = ({ session }: { session: Session }) => {
  const qc = useQueryClient();
  const [mode, setMode] = useState<"days" | "none">(session.retentionDays === null ? "none" : "days");
  const [days, setDays] = useState(String(session.retentionDays ?? 30));
  const [preview, setPreview] = useState<RetentionPreview | null>(null);
  const value = mode === "none" ? null : Number(days);
  const invalid = mode === "days" && !(Number(days) >= 1 && Number.isInteger(Number(days)));
  const unchanged = value === session.retentionDays;

  const check = useMutation({
    mutationFn: () => collectorApi.retentionPreview(session.id, value),
    onSuccess: (p) => (p.isReduction ? setPreview(p) : apply.mutate(undefined)),
  });
  const apply = useMutation({
    mutationFn: (confirmed?: number) => collectorApi.changeRetention(session.id, value, confirmed),
    onSuccess: () => {
      toast.success("Prazo de retenção alterado.");
      setPreview(null);
      qc.invalidateQueries({ queryKey: ["session", session.id] });
    },
    onError: (e) => {
      if (e instanceof ApiError && e.status === 409 && e.data) setPreview(e.data as RetentionPreview);
    },
  });

  return (
    <Card>
      <CardHeader>
        <CardTitle>Retenção</CardTitle>
        <CardDescription>
          Atual: {session.retentionDays === null ? "sem exclusão automática" : `${session.retentionDays} dias pelo horário de recebimento`}.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-3">
        <RadioGroup value={mode} onValueChange={(v) => setMode(v as "days" | "none")} className="space-y-2">
          <div className="flex items-center gap-2">
            <RadioGroupItem value="days" id="rd" /><Label htmlFor="rd">Manter por</Label>
            <Input className="w-20" type="number" min={1} value={days} disabled={mode !== "days"} onChange={(e) => setDays(e.target.value)} /> dias
          </div>
          <div className="flex items-center gap-2"><RadioGroupItem value="none" id="rn" /><Label htmlFor="rn">Sem exclusão automática</Label></div>
        </RadioGroup>
        {(check.error || (apply.error && !(apply.error instanceof ApiError && apply.error.status === 409))) && <ErrorAlert error={check.error ?? apply.error} title="Não foi possível alterar" />}
        <Button variant="outline" disabled={invalid || unchanged || check.isPending || apply.isPending} onClick={() => check.mutate()}>
          {(check.isPending || apply.isPending) && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}Aplicar novo prazo
        </Button>
      </CardContent>

      <Dialog open={!!preview} onOpenChange={(v) => !v && setPreview(null)}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Reduzir o prazo de retenção?</DialogTitle>
            <DialogDescription>
              Com {preview?.retentionDays} dias, os registros recebidos antes de {formatUtcBR(preview?.cutoffUtc)} serão excluídos na próxima limpeza.
            </DialogDescription>
          </DialogHeader>
          {preview && (
            <div className="grid grid-cols-3 gap-3">
              <Stat label="Mensagens" value={formatNumber(preview.affectedMessages)} />
              <Stat label="Eventos" value={formatNumber(preview.affectedEvents)} />
              <Stat label="Payload" value={formatBytes(preview.affectedBytes)} />
            </div>
          )}
          <p className="text-xs text-muted-foreground">Exportações já feitas não são afetadas.</p>
          <DialogFooter>
            <Button variant="outline" onClick={() => setPreview(null)}>Cancelar</Button>
            <Button variant="destructive" disabled={apply.isPending} onClick={() => apply.mutate(preview!.affectedMessages)}>
              {apply.isPending && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}Confirmar redução
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </Card>
  );
};

/** Acompanhamento de uma sessão: prazo, contadores, conexão x recepção, lacunas e últimas notificações. */
const SessionDetail = () => {
  const id = Number(useParams().id);
  const qc = useQueryClient();
  const [confirmStop, setConfirmStop] = useState(false);

  const session = useQuery({
    queryKey: ["session", id],
    queryFn: () => collectorApi.session(id),
    refetchInterval: (q) => (q.state.data?.state === "Running" ? 2000 : false),
  });
  const running = session.data?.state === "Running";
  const incidents = useQuery({ queryKey: ["incidents", id], queryFn: () => collectorApi.incidents(id), refetchInterval: running ? 5000 : false });
  const segments = useQuery({ queryKey: ["segments", id], queryFn: () => collectorApi.segments(id), refetchInterval: running ? 5000 : false });
  const recent = useQuery({
    queryKey: ["events", "recent", id],
    queryFn: () => collectorApi.events({ sessionId: id, pageSize: 20 }),
    refetchInterval: running ? 3000 : false,
  });

  const stop = useMutation({
    mutationFn: () => collectorApi.stopSession(id),
    onSuccess: () => {
      toast.success("Encerramento solicitado. Os dados coletados são mantidos.");
      setConfirmStop(false);
      qc.invalidateQueries({ queryKey: ["session", id] });
    },
  });

  if (session.isLoading) return <Loading />;
  if (session.error) return <ErrorAlert error={session.error} />;
  const s = session.data!;
  const live = s.live;
  const sinceData = secondsSince(live?.lastDocumentAtUtc);
  const lostOrFailed = s.messagesLost > 0 || s.health !== "Healthy";

  return (
    <>
      <Link to="/" className="mb-3 inline-flex items-center gap-1 text-sm text-muted-foreground hover:text-foreground"><ArrowLeft className="h-4 w-4" />Acompanhamento</Link>
      <PageHeader
        title={`Coleta ${s.id} — ${s.cameraName ?? ""}`}
        description={`${s.profile} · ${s.options.allTopics ? "todos os eventos" : s.options.eventTopics.join(" | ")}${s.options.includeAnalyticsPolygon ? " · frames de cena" : ""} · xinternal_data ${s.options.includeXInternalData ? "incluído" : "excluído"}`}
        actions={running && !s.stopRequestedAtUtc && (
          <Button variant="destructive" onClick={() => setConfirmStop(true)}><Square className="mr-1 h-4 w-4" />Encerrar coleta</Button>
        )}
      />

      <div className="mb-4 flex flex-wrap items-center gap-2">
        <SessionStateBadge state={s.state} />
        <ConnectionBadge running={running} connected={!!live?.connected} />
        <HealthBadge health={s.health} />
        {s.stopRequestedAtUtc && running && <span className="text-sm text-muted-foreground">Encerramento solicitado em {formatUtcBR(s.stopRequestedAtUtc)}…</span>}
      </div>
      {s.stateReason && <p className="mb-2 text-sm text-muted-foreground">{s.stateReason}</p>}
      {s.healthMessage && <div className="mb-4"><ErrorAlert title="Integridade da captura" error={new Error(s.healthMessage)} /></div>}
      {running && live?.lastError && !live.connected && (
        <div className="mb-4"><ErrorAlert title="Última falha de conexão" error={new Error(`${live.lastError}${live.nextRetryAtUtc ? ` — nova tentativa às ${formatUtcBR(live.nextRetryAtUtc)}` : ""}`)} /></div>
      )}

      <div className="mb-6 grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
        <Stat label="Tempo restante" value={running ? (s.endsAtUtc ? formatDuration(s.remainingSeconds) : "Contínua") : "—"}
          hint={`Início ${formatUtcBR(s.startedAtUtc)} · prazo ${s.endsAtUtc ? formatUtcBR(s.endsAtUtc) : "manual"}`} />
        <Stat label="Conexão verificada" value={live?.connected ? "Ativa" : running ? "Inativa" : "—"}
          hint={`Última verificação: ${formatUtcBR(live?.lastVerifiedAtUtc)}`} emphasis={running && !live?.connected ? "warn" : undefined} />
        <Stat label="Último dado recebido" value={sinceData === null ? "—" : `há ${formatDuration(sinceData)}`}
          hint="Ausência de eventos não indica perda de conexão." />
        <Stat label="Fila de gravação" value={formatNumber(live?.queueDepth)} />
        <Stat label="Recebidas" value={formatNumber(s.messagesReceived)} />
        <Stat label="Persistidas" value={formatNumber(s.messagesPersisted)} hint={`${formatNumber(s.eventsNormalized)} eventos normalizados`} />
        <Stat label="Excluídas por escolha" value={formatNumber(s.messagesExcluded)} hint={s.options.includeXInternalData ? undefined : "Mensagens só com xinternal_data"} />
        <Stat label="Perdidas / falhas de parsing" value={`${formatNumber(s.messagesLost)} / ${formatNumber(s.parseFailures)}`}
          emphasis={lostOrFailed ? "bad" : undefined} hint={`${s.reconnections} reconexão(ões)`} />
      </div>

      <div className="mb-6 grid gap-6 lg:grid-cols-[2fr_1fr]">
        <Card>
          <CardHeader><CardTitle>Lacunas e falhas</CardTitle><CardDescription>Eventos do intervalo de cada lacuna não foram recebidos e não são recuperados.</CardDescription></CardHeader>
          <CardContent>
            {incidents.data?.length === 0 && <p className="text-sm text-muted-foreground">Nenhum incidente registrado.</p>}
            {incidents.data && incidents.data.length > 0 && (
              <Table>
                <TableHeader><TableRow><TableHead>Tipo</TableHead><TableHead>Início</TableHead><TableHead>Fim</TableHead><TableHead>Motivo</TableHead></TableRow></TableHeader>
                <TableBody>
                  {incidents.data.map((i) => (
                    <TableRow key={i.id}>
                      <TableCell className="whitespace-nowrap">{incidentLabel[i.type] ?? i.type}</TableCell>
                      <TableCell className="whitespace-nowrap">{formatUtcBR(i.startedAtUtc)}</TableCell>
                      <TableCell className="whitespace-nowrap">{i.endedAtUtc ? formatUtcBR(i.endedAtUtc) : "em aberto"}</TableCell>
                      <TableCell className="text-xs">{i.reason}{i.affectedRecords ? ` (${i.affectedRecords} registro(s))` : ""}</TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            )}
            {segments.data && segments.data.length > 0 && (
              <div className="mt-4">
                <div className="mb-1 text-xs font-medium uppercase text-muted-foreground">Segmentos de conexão</div>
                <ul className="space-y-1 text-xs">
                  {segments.data.map((g, idx) => (
                    <li key={g.id}>#{idx + 1}: {formatUtcBR(g.connectedAtUtc)} → {g.disconnectedAtUtc ? formatUtcBR(g.disconnectedAtUtc) : "conectado"}{g.disconnectReason ? ` — ${g.disconnectReason}` : ""}</li>
                  ))}
                </ul>
              </div>
            )}
          </CardContent>
        </Card>
        <RetentionCard key={`${s.id}-${s.retentionDays}`} session={s} />
      </div>

      <Card>
        <CardHeader className="flex-row items-center justify-between space-y-0">
          <div><CardTitle>Últimas notificações</CardTitle><CardDescription>Initialized é estado inicial apresentado ao assinante, não entrada de caminhão.</CardDescription></div>
          <Button variant="outline" size="sm" asChild><Link to={`/eventos?sessionId=${s.id}`}>Consultar todos</Link></Button>
        </CardHeader>
        <CardContent>
          {recent.error && <ErrorAlert error={recent.error} />}
          {recent.data && <EventTable events={recent.data.items} />}
        </CardContent>
      </Card>

      <Dialog open={confirmStop} onOpenChange={setConfirmStop}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Encerrar a coleta {s.id}?</DialogTitle>
            <DialogDescription>A fila pendente é gravada e a assinatura fechada. Os dados coletados são mantidos.</DialogDescription>
          </DialogHeader>
          {stop.error && <ErrorAlert error={stop.error} title="Não foi possível encerrar" />}
          <DialogFooter>
            <Button variant="outline" onClick={() => setConfirmStop(false)}>Cancelar</Button>
            <Button variant="destructive" disabled={stop.isPending} onClick={() => stop.mutate()}>
              {stop.isPending && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}Encerrar
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </>
  );
};

export default SessionDetail;
