import { useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ErrorAlert, Loading, PageHeader } from "@/components/common/Feedback";
import { collectorApi } from "@/lib/collectorApi";
import { formatDuration, formatNumber, formatUtcBR } from "@/lib/dateBR";
import type { AnalyticsFilters, AnalyticsReport, AnalyticsRule, AnalyticsRuleKind } from "@/lib/types";
import { onlyCameras } from "@/lib/types";

const ALL = "all";

const KIND: Record<AnalyticsRuleKind, { label: string; value: string }> = {
  Counting: { label: "Contagem", value: "cruzamentos" },
  Occupancy: { label: "Ocupação", value: "pico de objetos" },
  State: { label: "Estado", value: "ativações" },
  Event: { label: "Evento", value: "ocorrências" },
};

const CLASS_LABEL: Record<string, string> = {
  Human: "Pessoas", Vehicle: "Veículos", Car: "Carros", Truck: "Caminhões", Bus: "Ônibus", Bike: "Bicicletas/motos", OtherVehicle: "Outros veículos", Unknown: "Sem classe",
};

const ruleName = (r: AnalyticsRule) =>
  r.scenarioKey ? r.name ?? `Cenário ${r.scenarioKey}` : r.topic.split("/").slice(-2).join("/").replace(/tns1:|tnsaxis:/g, "");

const bucketLabel = (iso: string, hours: number) => {
  const text = formatUtcBR(iso);
  return hours === 24 ? text.slice(0, 5) : `${text.slice(0, 5)} ${text.slice(11, 13)}h`;
};

const Details = ({ rule }: { rule: AnalyticsRule }) => {
  const notes: string[] = [];
  const c = rule.counting;
  if (c) notes.push(`contado desde ${formatUtcBR(c.sinceUtc)}`);
  if (c?.fromIntervals) notes.push("calculado pelos resumos por minuto: a coleta não recebeu os cruzamentos");
  if (c && c.withoutEvent > 0) notes.push(`${formatNumber(c.withoutEvent)} incluído(s) pelo acumulado, sem evento recebido`);
  if (c && c.unplaced > 0) notes.push(`${formatNumber(c.unplaced)} fora da série, sem hora conhecida`);
  if (c && c.intervalsDiverging > 0) notes.push(`${formatNumber(c.intervalsDiverging)} de ${formatNumber(c.intervalsChecked)} resumos por minuto diferem dos cruzamentos recebidos`);
  if (rule.kind === "Occupancy") notes.push(`com objeto: ${formatDuration(rule.activeSeconds)}`);
  if (rule.kind === "Occupancy" && rule.currentOccupancy !== null) notes.push(`última leitura: ${formatNumber(rule.currentOccupancy)}`);
  if (rule.kind === "State") notes.push(`tempo ativo: ${formatDuration(rule.activeSeconds)}`);
  if (rule.activeSinceUtc) notes.push(`ativo desde ${formatUtcBR(rule.activeSinceUtc)}`);
  if (rule.alerts > 0) notes.push(`${formatNumber(rule.alerts)} alerta(s) de limite`);
  if (rule.interrupted > 0) notes.push(`${formatNumber(rule.interrupted)} vez(es) com o fim não recebido`);
  return notes.length === 0 ? <span className="text-muted-foreground">—</span> : <ul className="space-y-0.5 text-xs">{notes.map((n) => <li key={n}>{n}</li>)}</ul>;
};

const Series = ({ rule, hours }: { rule: AnalyticsRule; hours: number }) => {
  const max = Math.max(...rule.buckets.map((b) => b.value), 1);
  return (
    <div className="space-y-1">
      {rule.buckets.map((b) => (
        <div key={b.startUtc} className="grid grid-cols-[5.5rem_1fr_4rem] items-center gap-3 text-sm">
          <span className="whitespace-nowrap tabular-nums text-muted-foreground">{bucketLabel(b.startUtc, hours)}</span>
          <div className="h-4 rounded-sm bg-muted"><div className="h-full rounded-sm bg-primary" style={{ width: `${(b.value / max) * 100}%` }} /></div>
          <span className="text-right tabular-nums">{formatNumber(b.value)}</span>
        </div>
      ))}
    </div>
  );
};

const FlowCards = ({ data }: { data: AnalyticsReport }) => {
  if (!data.flow) return null;
  const starts = data.rules.filter((r) => r.direction !== "None" && r.counting).map((r) => new Date(r.counting!.sinceUtc).getTime());
  const uneven = Math.max(...starts) - Math.min(...starts) > 60_000;
  return (
    <Card>
      <CardHeader>
        <CardTitle className="text-base">Entradas e saídas</CardTitle>
        <CardDescription>
          Soma das regras com IN/ENTRADA ou OUT/SAÍDA no nome. O saldo vale só para o período: não é a quantidade de pessoas no local.
        </CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4 sm:grid-cols-3">
        {([["Entradas", data.flow.entries], ["Saídas", data.flow.exits], ["Saldo do período", data.flow.balance]] as const).map(([label, value]) => (
          <div key={label}>
            <p className="text-sm text-muted-foreground">{label}</p>
            <p className="text-3xl font-semibold tabular-nums">{formatNumber(value)}</p>
          </div>
        ))}
        {uneven && (
          <p className="text-sm text-amber-700 sm:col-span-3">
            As regras não estão contadas desde o mesmo instante (veja "contado desde" em cada uma), então o saldo pode estar distorcido.
            Zere os contadores juntos na câmera ou escolha um período posterior ao último reset.
          </p>
        )}
      </CardContent>
    </Card>
  );
};

/** Indicadores de qualquer regra de analítico, de qualquer câmera, medidos pelo que a regra publica. */
const Analytics = () => {
  const cameras = useQuery({ queryKey: ["cameras"], queryFn: collectorApi.cameras, select: onlyCameras });
  const [cameraId, setCameraId] = useState(ALL);
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const [system, setSystem] = useState(false);
  const [filters, setFilters] = useState<AnalyticsFilters>({});
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const report = useQuery({ queryKey: ["analytics", filters], queryFn: () => collectorApi.analytics(filters) });

  if (cameras.isLoading) return <Loading />;
  if (cameras.error) return <ErrorAlert error={cameras.error} />;

  const apply = () => {
    const next = { cameraId: cameraId === ALL ? undefined : Number(cameraId), from: from || undefined, to: to || undefined, includeSystemEvents: system || undefined };
    if (JSON.stringify(next) === JSON.stringify(filters)) report.refetch();
    else setFilters(next);
  };
  const cameraName = (id: number | null) => id === null ? "Sem câmera" : cameras.data?.find((c) => c.id === id)?.name ?? `Câmera ${id}`;
  const data = report.data;
  const selected = data?.rules.find((r) => r.id === selectedId) ?? data?.rules.find((r) => r.buckets.length > 0);

  return (
    <>
      <PageHeader title="Analíticos"
        description="Indicadores de cada regra configurada nas câmeras: contagem, ocupação, estado ou evento. Não depende de vínculo com doca." />

      <Card className="mb-6">
        <CardContent className="pt-6">
          <div className="grid gap-4 md:grid-cols-3">
            <div className="space-y-1.5">
              <Label>Câmera</Label>
              <Select value={cameraId} onValueChange={setCameraId}>
                <SelectTrigger><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem value={ALL}>Todas</SelectItem>
                  {cameras.data?.map((c) => <SelectItem key={c.id} value={String(c.id)}>{c.name}</SelectItem>)}
                </SelectContent>
              </Select>
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="from">De</Label>
              <Input id="from" type="datetime-local" value={from} onChange={(e) => setFrom(e.target.value)} />
              <p className="text-xs text-muted-foreground">Vazio = 24 h antes do fim.</p>
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="to">Até</Label>
              <Input id="to" type="datetime-local" value={to} onChange={(e) => setTo(e.target.value)} />
              <p className="text-xs text-muted-foreground">Vazio = agora.</p>
            </div>
          </div>
          <div className="mt-4 flex flex-wrap items-center gap-4">
            <Button onClick={apply} disabled={report.isFetching}>Consultar</Button>
            <label className="flex cursor-pointer items-center gap-2 text-sm">
              <Checkbox checked={system} onCheckedChange={(v) => setSystem(v === true)} />
              Incluir eventos do sistema (E/S, rede, armazenamento)
            </label>
          </div>
        </CardContent>
      </Card>

      {report.isFetching && <Loading text="Calculando…" />}
      {report.error && <ErrorAlert error={report.error} title="Consulta não realizada" />}

      {data && !report.isFetching && (
        <div className="space-y-6">
          <FlowCards data={data} />
          <Card>
            <CardHeader>
              <CardTitle className="text-base">Regras</CardTitle>
              <CardDescription>{formatUtcBR(data.fromUtc)} a {formatUtcBR(data.toUtc)}. Clique em uma regra para ver a série.</CardDescription>
            </CardHeader>
            <CardContent>
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>Câmera</TableHead>
                    <TableHead>Regra</TableHead>
                    <TableHead>Medida</TableHead>
                    <TableHead className="text-right">Valor</TableHead>
                    <TableHead>Por classe</TableHead>
                    <TableHead>Detalhes</TableHead>
                    <TableHead>Último evento</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {data.rules.length === 0 && (
                    <TableRow><TableCell colSpan={7} className="py-6 text-center text-muted-foreground">Nenhuma regra com eventos no período.</TableCell></TableRow>
                  )}
                  {data.rules.map((r) => (
                    <TableRow key={r.id} data-state={r.id === selected?.id ? "selected" : undefined}>
                      <TableCell>{cameraName(r.cameraId)}</TableCell>
                      <TableCell>
                        <button type="button" className="text-left font-medium hover:underline" onClick={() => setSelectedId(r.id)}>{ruleName(r)}</button>
                        <span className="block text-xs text-muted-foreground">
                          {r.scenarioKey ? `Dispositivo ${r.device} · cenário ${r.scenarioKey}${r.scenarioType ? ` · ${r.scenarioType}` : ""}` : r.name}
                        </span>
                      </TableCell>
                      <TableCell>
                        <Badge variant="outline">{KIND[r.kind].label}</Badge>
                        {r.direction !== "None" && <Badge variant="secondary" className="ml-1">{r.direction === "In" ? "Entrada" : "Saída"}</Badge>}
                      </TableCell>
                      <TableCell className="text-right tabular-nums">
                        <span className="font-semibold">{formatNumber(r.value)}</span>
                        <span className="block text-xs text-muted-foreground">{KIND[r.kind].value}</span>
                      </TableCell>
                      <TableCell className="text-sm">
                        {Object.entries(r.classes).map(([k, v]) => <span key={k} className="block whitespace-nowrap">{CLASS_LABEL[k] ?? k}: {formatNumber(v)}</span>)}
                        {Object.keys(r.classes).length === 0 && <span className="text-muted-foreground">—</span>}
                      </TableCell>
                      <TableCell><Details rule={r} /></TableCell>
                      <TableCell className="whitespace-nowrap">{formatUtcBR(r.lastEventUtc)}</TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </CardContent>
          </Card>

          {selected && (
            <Card>
              <CardHeader>
                <CardTitle className="text-base">{ruleName(selected)} — {KIND[selected.kind].value} por {data.bucketHours === 24 ? "dia" : "hora"}</CardTitle>
                <CardDescription>{cameraName(selected.cameraId)} · horário da câmera, em Brasília. Intervalos sem registro não aparecem.</CardDescription>
              </CardHeader>
              <CardContent>
                {selected.buckets.length > 0 ? <Series rule={selected} hours={data.bucketHours} /> : <p className="text-sm text-muted-foreground">Sem ocorrências no período.</p>}
              </CardContent>
            </Card>
          )}
        </div>
      )}
    </>
  );
};

export default Analytics;
