import { useState } from "react";
import { AlertTriangle, CheckCircle2, CircleAlert } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { ErrorAlert, Loading, PageHeader, Stat } from "@/components/common/Feedback";
import { useDetectionQuality } from "@/hooks/useQuality";
import { formatDuration, formatNumber, formatUtcBR, localInputHoursAgo } from "@/lib/dateBR";
import type { DockQuality, QualityFilters, QualitySeverity } from "@/lib/types";

const SEVERITY: Record<QualitySeverity, { label: string; variant: "default" | "secondary" | "destructive" | "outline"; Icon: typeof CheckCircle2; tone: string }> = {
  Ok: { label: "sem inconsistências", variant: "outline", Icon: CheckCircle2, tone: "text-green-600" },
  Warning: { label: "atenção", variant: "secondary", Icon: AlertTriangle, tone: "text-amber-600" },
  Alert: { label: "alerta", variant: "destructive", Icon: CircleAlert, tone: "text-destructive" },
};

const percent = (part: number, whole: number) => (whole > 0 ? `${((part / whole) * 100).toLocaleString("pt-BR", { maximumFractionDigits: 1 })}%` : "—");

const DockCard = ({ dock, tolerance }: { dock: DockQuality; tolerance: number }) => {
  const s = SEVERITY[dock.severity];
  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center gap-3 text-base">
          Doca {dock.dockCode}
          <Badge variant={s.variant}>{s.label}</Badge>
        </CardTitle>
        <CardDescription>
          {formatNumber(dock.stays)} permanência(s), {formatDuration(dock.occupiedSeconds)} de ocupação · último dado {formatUtcBR(dock.lastDataUtc)}
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-5">
        <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
          <Stat label="Quedas de detecção" value={formatNumber(dock.drops)}
            hint={`${dock.dropsPerHour.toLocaleString("pt-BR", { maximumFractionDigits: 0 })} por hora · ${percent(dock.zeroSecondsInStays, dock.occupiedSeconds)} do tempo`} />
          <Stat label="Maior queda" value={`${dock.longestDropSeconds.toLocaleString("pt-BR", { maximumFractionDigits: 0 })} s`}
            hint={`tolerância de ${tolerance} s`} emphasis={dock.longestDropSeconds >= tolerance * 0.75 ? "warn" : undefined} />
          <Stat label="Mais de um veículo na vaga" value={formatDuration(dock.overCountSeconds)}
            hint={`máximo contado: ${dock.maxCount} · ${percent(dock.overCountSeconds, dock.occupiedSeconds)} do tempo`}
            emphasis={dock.maxCount >= 2 && dock.overCountSeconds > 0 ? "warn" : undefined} />
          <Stat label="Possíveis cortes" value={formatNumber(dock.splits.length)}
            hint={`${formatNumber(dock.shortOccupancies)} ocupação(ões) curta(s) descartada(s)`} emphasis={dock.splits.length > 0 ? "bad" : undefined} />
        </div>

        <ul className="space-y-3">
          {dock.findings.map((f) => {
            const fs = SEVERITY[f.severity];
            return (
              <li key={f.code} className="flex gap-3">
                <fs.Icon className={`mt-0.5 h-4 w-4 shrink-0 ${fs.tone}`} aria-hidden="true" />
                <div>
                  <p className="text-sm font-medium">{f.message}</p>
                  {f.severity !== "Ok" && <p className="text-sm text-muted-foreground">{f.suggestion}</p>}
                </div>
              </li>
            );
          })}
        </ul>

        {dock.splits.length > 0 && (
          <p className="text-sm text-muted-foreground">
            Horários para conferir na gravação: {dock.splits.map((x) => `${formatUtcBR(x.endUtc)} (${Math.round(x.gapSeconds)} s vazia)`).join("; ")}.
          </p>
        )}
      </CardContent>
    </Card>
  );
};

/** Checagens de qualidade da detecção das docas: regras fixas sobre os eventos gravados no coletor. */
const Quality = () => {
  const [from, setFrom] = useState(() => localInputHoursAgo(24));
  const [to, setTo] = useState("");
  const [filters, setFilters] = useState<QualityFilters>({});
  const report = useDetectionQuality(filters);

  return (
    <>
      <PageHeader title="Qualidade da detecção"
        description="Checagens automáticas sobre os eventos gravados no coletor: quedas de detecção, veículos vizinhos contados na vaga, permanências possivelmente cortadas e falta de dados. Não usam internet e não alteram permanências, cores nem alertas." />

      <Card className="mb-6">
        <CardContent className="pt-6">
          <form className="grid gap-4 md:grid-cols-4" onSubmit={(e) => { e.preventDefault(); setFilters({ from: from || undefined, to: to || undefined }); }}>
            <div className="space-y-1.5"><Label htmlFor="q-from">De</Label><Input id="q-from" type="datetime-local" value={from} onChange={(e) => setFrom(e.target.value)} /></div>
            <div className="space-y-1.5">
              <Label htmlFor="q-to">Até</Label>
              <Input id="q-to" type="datetime-local" value={to} onChange={(e) => setTo(e.target.value)} />
              <p className="text-xs text-muted-foreground">Vazio = agora.</p>
            </div>
            <div className="pt-6"><Button type="submit" disabled={report.isFetching}>Analisar</Button></div>
          </form>
        </CardContent>
      </Card>

      {report.isLoading && <Loading text="Analisando…" />}
      {report.error && <ErrorAlert error={report.error} title="Análise não realizada" />}
      {report.data && (
        <div className="space-y-6">
          <p className="text-sm text-muted-foreground">
            {formatUtcBR(report.data.fromUtc)} a {formatUtcBR(report.data.toUtc)} · tolerância {report.data.gapToleranceSeconds} s ·
            duração mínima {report.data.minimumDurationSeconds} s
          </p>
          {report.data.docks.length === 0 && (
            <Card><CardContent className="py-8 text-center text-muted-foreground">Nenhuma doca vinculada. Vincule um cenário a uma doca em Docas.</CardContent></Card>
          )}
          {report.data.docks.map((d) => <DockCard key={`${d.cameraId}-${d.dockCode}`} dock={d} tolerance={report.data!.gapToleranceSeconds} />)}
        </div>
      )}
    </>
  );
};

export default Quality;
