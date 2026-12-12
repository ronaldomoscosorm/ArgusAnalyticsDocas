import { useQuery } from "@tanstack/react-query";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { ErrorAlert, Loading, PageHeader, Stat } from "@/components/common/Feedback";
import { collectorApi } from "@/lib/collectorApi";
import { formatBytes, formatNumber, formatUtcBR } from "@/lib/dateBR";

/** Saúde do serviço, armazenamento e última limpeza por retenção. */
const Diagnostics = () => {
  const health = useQuery({ queryKey: ["health"], queryFn: collectorApi.health, refetchInterval: 5000 });
  const storage = useQuery({ queryKey: ["storage"], queryFn: collectorApi.storage, refetchInterval: 30000 });
  const s = storage.data;
  const run = s?.lastRetentionRun;
  const lowDisk = s?.freeDiskBytes !== null && s?.freeDiskBytes !== undefined && s.freeDiskBytes < 5 * 1024 ** 3;

  return (
    <>
      <PageHeader title="Diagnóstico" description="Estado do serviço Windows e do banco local." />
      {health.error && <div className="mb-4"><ErrorAlert error={health.error} title="Serviço inacessível" /></div>}
      {health.data && (
        <div className="mb-6 grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
          <Stat label="Banco de dados" value={health.data.databaseOk ? "OK" : "Indisponível"} emphasis={health.data.databaseOk ? undefined : "bad"} hint={`Versão ${health.data.version}`} />
          <Stat label="Coletas em andamento" value={health.data.runningSessions} />
          <Stat label="Com conexão ativa" value={health.data.connectedSessions} hint="Conexão RTSP verificada; não indica eventos recentes." />
          <Stat label="Com possível perda" value={health.data.degradedSessions} emphasis={health.data.degradedSessions > 0 ? "warn" : undefined} />
        </div>
      )}

      {storage.isLoading && <Loading />}
      {storage.error && <ErrorAlert error={storage.error} />}
      {s && (
        <div className="grid gap-6 lg:grid-cols-2">
          <Card>
            <CardHeader>
              <CardTitle>Armazenamento</CardTitle>
              <CardDescription className="break-all font-mono text-xs">{s.databasePath}</CardDescription>
            </CardHeader>
            <CardContent className="grid grid-cols-2 gap-3">
              <Stat label="Banco" value={formatBytes(s.databaseBytes)} hint={`WAL ${formatBytes(s.walBytes)}`} />
              <Stat label="Espaço livre" value={formatBytes(s.freeDiskBytes)} emphasis={lowDisk ? "warn" : undefined} />
              <Stat label="Mensagens originais" value={formatNumber(s.rawMessages)} hint={`${formatBytes(s.payloadBytes)} de payload`} />
              <Stat label="Eventos normalizados" value={formatNumber(s.metadataEvents)} />
              <p className="col-span-2 text-xs text-muted-foreground">
                Exclusões não reduzem o arquivo imediatamente: o SQLite reutiliza o espaço liberado.
              </p>
            </CardContent>
          </Card>
          <Card>
            <CardHeader>
              <CardTitle>Última limpeza por retenção</CardTitle>
              <CardDescription>Executada periodicamente pelo serviço, pelo horário de recebimento.</CardDescription>
            </CardHeader>
            <CardContent>
              {!run && <p className="text-sm text-muted-foreground">Nenhuma limpeza executada desde o início do serviço.</p>}
              {run && (
                <div className="space-y-3">
                  {run.error && <ErrorAlert error={new Error(run.error)} title="A limpeza falhou" />}
                  <div className="grid grid-cols-3 gap-3">
                    <Stat label="Mensagens" value={formatNumber(run.messagesDeleted)} />
                    <Stat label="Eventos" value={formatNumber(run.eventsDeleted)} />
                    <Stat label="Payload" value={formatBytes(run.bytesDeleted)} />
                  </div>
                  <p className="text-xs text-muted-foreground">
                    {formatUtcBR(run.startedAtUtc)} → {formatUtcBR(run.finishedAtUtc)} · {run.sessionsEvaluated} sessão(ões) com prazo avaliada(s)
                  </p>
                </div>
              )}
            </CardContent>
          </Card>
        </div>
      )}
    </>
  );
};

export default Diagnostics;
