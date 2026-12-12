import { Link } from "react-router-dom";
import { useQuery } from "@tanstack/react-query";
import { Plus } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ErrorAlert, Loading, PageHeader } from "@/components/common/Feedback";
import { ConnectionBadge, HealthBadge, SessionStateBadge } from "@/components/common/StatusBadges";
import { collectorApi } from "@/lib/collectorApi";
import { formatDuration, formatNumber, formatUtcBR } from "@/lib/dateBR";

/** Lista de sessões com estado em tempo real das que estão em andamento. */
const Monitoring = () => {
  const sessions = useQuery({ queryKey: ["sessions"], queryFn: collectorApi.sessions, refetchInterval: 3000 });

  return (
    <>
      <PageHeader
        title="Acompanhamento"
        description="Sessões de coleta. A captura continua com esta página fechada enquanto o serviço estiver em execução."
        actions={<Button asChild><Link to="/coleta/nova"><Plus className="mr-1 h-4 w-4" />Nova coleta</Link></Button>}
      />
      {sessions.isLoading && <Loading />}
      {sessions.error && <ErrorAlert error={sessions.error} />}
      {sessions.data && sessions.data.length === 0 && (
        <Card><CardContent className="py-10 text-center text-sm text-muted-foreground">
          Nenhuma coleta registrada. Cadastre uma câmera e inicie uma nova coleta.
        </CardContent></Card>
      )}
      {sessions.data && sessions.data.length > 0 && (
        <Card>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>#</TableHead>
                <TableHead>Câmera</TableHead>
                <TableHead>Estado</TableHead>
                <TableHead>Conexão</TableHead>
                <TableHead>Integridade</TableHead>
                <TableHead>Início</TableHead>
                <TableHead>Término / restante</TableHead>
                <TableHead className="text-right">Persistidas</TableHead>
                <TableHead className="text-right">Eventos</TableHead>
                <TableHead className="text-right">Reconexões</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {sessions.data.map((s) => (
                <TableRow key={s.id} className="cursor-pointer">
                  <TableCell><Link className="font-medium text-primary underline-offset-4 hover:underline" to={`/sessoes/${s.id}`}>{s.id}</Link></TableCell>
                  <TableCell>{s.cameraName}</TableCell>
                  <TableCell><SessionStateBadge state={s.state} /></TableCell>
                  <TableCell><ConnectionBadge running={s.state === "Running"} connected={!!s.live?.connected} /></TableCell>
                  <TableCell><HealthBadge health={s.health} /></TableCell>
                  <TableCell className="whitespace-nowrap">{formatUtcBR(s.startedAtUtc)}</TableCell>
                  <TableCell className="whitespace-nowrap">
                    {s.state === "Running"
                      ? s.endsAtUtc ? `${formatDuration(s.remainingSeconds)} restantes` : "Contínua"
                      : formatUtcBR(s.finishedAtUtc)}
                  </TableCell>
                  <TableCell className="text-right tabular-nums">{formatNumber(s.messagesPersisted)}</TableCell>
                  <TableCell className="text-right tabular-nums">{formatNumber(s.eventsNormalized)}</TableCell>
                  <TableCell className="text-right tabular-nums">{s.reconnections}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Card>
      )}
    </>
  );
};

export default Monitoring;
