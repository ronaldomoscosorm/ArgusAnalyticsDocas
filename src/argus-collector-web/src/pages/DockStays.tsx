import { useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { Download } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ErrorAlert, Loading, PageHeader } from "@/components/common/Feedback";
import { collectorApi } from "@/lib/collectorApi";
import { formatDuration, formatNumber, formatUtcBR, localInputHoursAgo } from "@/lib/dateBR";
import type { DockStayEnd, DockStayFilters } from "@/lib/types";
import { onlyCameras } from "@/lib/types";

const ALL = "all";

const LEVEL_CLASS: Record<string, string> = {
  Amarelo: "bg-yellow-300 text-yellow-950 hover:bg-yellow-300",
  Laranja: "bg-orange-500 text-white hover:bg-orange-500",
  Vermelho: "bg-red-600 text-white hover:bg-red-600",
  Roxo: "bg-purple-700 text-white hover:bg-purple-700",
};

const END_LABEL: Record<DockStayEnd, string> = { Closed: "encerrada", Open: "em andamento", Interrupted: "dados interrompidos" };

/** Permanência por doca calculada pelo coletor a partir da contagem dos cenários vinculados. */
const DockStays = () => {
  const cameras = useQuery({ queryKey: ["cameras"], queryFn: collectorApi.cameras, select: onlyCameras });
  const mappings = useQuery({ queryKey: ["docks", "mappings", "all"], queryFn: () => collectorApi.dockMappings() });
  const [cameraId, setCameraId] = useState(ALL);
  const [dock, setDock] = useState(ALL);
  const [from, setFrom] = useState(() => localInputHoursAgo(24));
  const [to, setTo] = useState("");
  const [tolerance, setTolerance] = useState("60");
  const [minimum, setMinimum] = useState("60");
  const [filters, setFilters] = useState<DockStayFilters | null>(null);

  const report = useQuery({ queryKey: ["dock-stays", filters], queryFn: () => collectorApi.dockStays(filters!), enabled: !!filters });

  const docks = [...new Set((mappings.data ?? [])
    .filter((m) => cameraId === ALL || m.cameraId === Number(cameraId))
    .map((m) => m.dockCode))].sort();
  const cameraName = (id: number) => cameras.data?.find((c) => c.id === id)?.name ?? `Câmera ${id}`;

  const calculate = () => setFilters({
    cameraId: cameraId === ALL ? undefined : Number(cameraId),
    dockCode: dock === ALL ? undefined : dock,
    from: from || undefined,
    to: to || undefined,
    gapToleranceSeconds: tolerance === "" ? undefined : Number(tolerance),
    minimumDurationSeconds: minimum === "" ? undefined : Number(minimum),
  });

  if (cameras.isLoading || mappings.isLoading) return <Loading />;
  if (cameras.error || mappings.error) return <ErrorAlert error={cameras.error ?? mappings.error} />;

  const data = report.data;
  return (
    <>
      <PageHeader title="Permanência por doca"
        description="Calculada pelo coletor a partir da contagem dos cenários vinculados à doca, sem depender dos alertas de tempo da câmera. A doca está ocupada quando qualquer cenário vinculado conta um objeto." />

      <Card className="mb-6">
        <CardContent className="pt-6">
          <div className="grid gap-4 md:grid-cols-3 lg:grid-cols-6">
            <div className="space-y-1.5">
              <Label>Câmera</Label>
              <Select value={cameraId} onValueChange={(v) => { setCameraId(v); setDock(ALL); }}>
                <SelectTrigger><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem value={ALL}>Todas</SelectItem>
                  {cameras.data?.map((c) => <SelectItem key={c.id} value={String(c.id)}>{c.name}</SelectItem>)}
                </SelectContent>
              </Select>
            </div>
            <div className="space-y-1.5">
              <Label>Doca</Label>
              <Select value={dock} onValueChange={setDock}>
                <SelectTrigger><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem value={ALL}>Todas vinculadas</SelectItem>
                  {docks.map((d) => <SelectItem key={d} value={d}>{d}</SelectItem>)}
                </SelectContent>
              </Select>
            </div>
            <div className="space-y-1.5"><Label htmlFor="from">De</Label><Input id="from" type="datetime-local" value={from} onChange={(e) => setFrom(e.target.value)} /></div>
            <div className="space-y-1.5">
              <Label htmlFor="to">Até</Label>
              <Input id="to" type="datetime-local" value={to} onChange={(e) => setTo(e.target.value)} />
              <p className="text-xs text-muted-foreground">Vazio = agora.</p>
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="tol">Tolerância (s)</Label>
              <Input id="tol" inputMode="numeric" value={tolerance} onChange={(e) => setTolerance(e.target.value.replace(/\D/g, ""))} />
              <p className="text-xs text-muted-foreground">Tempo vazio que não encerra a permanência (padrão 60 s).</p>
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="min">Duração mínima (s)</Label>
              <Input id="min" inputMode="numeric" value={minimum} onChange={(e) => setMinimum(e.target.value.replace(/\D/g, ""))} />
              <p className="text-xs text-muted-foreground">Ocupações menores são descartadas.</p>
            </div>
          </div>
          <div className="mt-4 flex gap-2">
            <Button onClick={calculate} disabled={report.isFetching}>Calcular</Button>
            {filters && data && (
              <Button variant="outline" asChild>
                <a href={collectorApi.dockStaysCsvUrl(filters)} download><Download className="mr-1 h-4 w-4" />Baixar CSV</a>
              </Button>
            )}
          </div>
          {docks.length === 0 && (
            <p className="mt-3 text-sm text-muted-foreground">Nenhum vínculo cenário → doca cadastrado. Cadastre em Docas para calcular permanências.</p>
          )}
        </CardContent>
      </Card>

      {report.isFetching && <Loading text="Calculando…" />}
      {report.error && <ErrorAlert error={report.error} title="Cálculo não realizado" />}

      {data && !report.isFetching && (
        <div className="space-y-6">
          <Card>
            <CardHeader>
              <CardTitle className="text-base">Resumo por doca</CardTitle>
              <CardDescription>
                {formatUtcBR(data.fromUtc)} a {formatUtcBR(data.toUtc)} · tolerância {data.parameters.gapToleranceSeconds} s ·
                mínimo {data.parameters.minimumDurationSeconds} s · interrupção após {data.parameters.maxSilenceSeconds} s sem dados ·
                faixas: {data.parameters.levels.map((l) => `${l.name} ≥ ${formatDuration(l.fromSeconds)}`).join(", ")}
              </CardDescription>
            </CardHeader>
            <CardContent>
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>Câmera</TableHead>
                    <TableHead>Doca</TableHead>
                    <TableHead>Cenários</TableHead>
                    <TableHead className="text-right">Permanências</TableHead>
                    <TableHead className="text-right">Descartadas</TableHead>
                    <TableHead className="text-right">Tempo ocupado</TableHead>
                    <TableHead className="text-right">Leituras</TableHead>
                    <TableHead>Dados de</TableHead>
                    <TableHead>até</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {data.docks.length === 0 && (
                    <TableRow><TableCell colSpan={9} className="py-6 text-center text-muted-foreground">Nenhuma doca vinculada no período.</TableCell></TableRow>
                  )}
                  {data.docks.map((d) => (
                    <TableRow key={`${d.cameraId}-${d.dockCode}`}>
                      <TableCell>{cameraName(d.cameraId)}</TableCell>
                      <TableCell className="font-medium">{d.dockCode}</TableCell>
                      <TableCell className="font-mono text-xs">{d.scenarios.join(", ")}</TableCell>
                      <TableCell className="text-right tabular-nums">{formatNumber(d.stays)}</TableCell>
                      <TableCell className="text-right tabular-nums">{formatNumber(d.discarded)}</TableCell>
                      <TableCell className="text-right tabular-nums">{formatDuration(d.occupiedSeconds)}</TableCell>
                      <TableCell className="text-right tabular-nums">
                        {formatNumber(d.countSamples)}
                        {d.ignoredSamples > 0 && <span className="block text-xs text-destructive">{formatNumber(d.ignoredSamples)} sem contagem</span>}
                      </TableCell>
                      <TableCell className="whitespace-nowrap">{formatUtcBR(d.firstDataUtc)}</TableCell>
                      <TableCell className="whitespace-nowrap">{formatUtcBR(d.lastDataUtc)}</TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </CardContent>
          </Card>

          <Card>
            <CardHeader>
              <CardTitle className="text-base">Permanências</CardTitle>
              <CardDescription>
                Faixa calculada pela duração. "Em andamento": ocupada no último dado, duração até ali. "Dados interrompidos": os eventos pararam de
                chegar e o fim real é desconhecido. "Início incerto": começou na primeira leitura do período e pode ter começado antes.
              </CardDescription>
            </CardHeader>
            <CardContent>
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>Doca</TableHead>
                    <TableHead>Placa</TableHead>
                    <TableHead>Início</TableHead>
                    <TableHead>Fim</TableHead>
                    <TableHead className="text-right">Duração</TableHead>
                    <TableHead>Faixa</TableHead>
                    <TableHead>Situação</TableHead>
                    <TableHead className="text-right">Quedas absorvidas</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {data.stays.length === 0 && (
                    <TableRow><TableCell colSpan={8} className="py-6 text-center text-muted-foreground">Nenhuma permanência no período.</TableCell></TableRow>
                  )}
                  {data.stays.map((s) => (
                    <TableRow key={`${s.cameraId}-${s.dockCode}-${s.startUtc}`}>
                      <TableCell className="font-medium">{s.dockCode}</TableCell>
                      <TableCell className="whitespace-nowrap font-mono">
                        {s.plate ?? <span className="font-sans text-muted-foreground">—</span>}
                        {(s.distinctPlates ?? 0) > 1 && <span className="block font-sans text-xs text-muted-foreground">{s.distinctPlates} placas lidas</span>}
                      </TableCell>
                      <TableCell className="whitespace-nowrap">
                        {formatUtcBR(s.startUtc)}
                        {s.startUncertain && <span className="block text-xs text-muted-foreground">início incerto</span>}
                      </TableCell>
                      <TableCell className="whitespace-nowrap">{s.end === "Closed" ? formatUtcBR(s.endUtc) : <span className="text-muted-foreground">{formatUtcBR(s.endUtc)}*</span>}</TableCell>
                      <TableCell className="text-right tabular-nums">{s.end === "Closed" ? "" : "≥ "}{formatDuration(s.durationSeconds)}</TableCell>
                      <TableCell>{s.level ? <Badge className={LEVEL_CLASS[s.level]}>{s.level}</Badge> : <span className="text-muted-foreground">—</span>}</TableCell>
                      <TableCell>{s.end === "Closed" ? <Badge variant="outline">{END_LABEL[s.end]}</Badge> : <Badge variant="secondary">{END_LABEL[s.end]}</Badge>}</TableCell>
                      <TableCell className="text-right tabular-nums">
                        {formatNumber(s.dropsMerged)}
                        {s.dropsMerged > 0 && <span className="block text-xs text-muted-foreground">maior {s.longestDropSeconds.toLocaleString("pt-BR", { maximumFractionDigits: 1 })} s</span>}
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </CardContent>
          </Card>
        </div>
      )}
    </>
  );
};

export default DockStays;
