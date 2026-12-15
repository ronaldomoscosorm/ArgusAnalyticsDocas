import { useState } from "react";
import { useSearchParams } from "react-router-dom";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { ChevronLeft, ChevronRight, Search } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { ErrorAlert, Loading, PageHeader } from "@/components/common/Feedback";
import { EventTable } from "@/components/events/EventTable";
import { ExportDialog } from "@/components/events/ExportDialog";
import { collectorApi } from "@/lib/collectorApi";
import { formatNumber } from "@/lib/dateBR";
import type { EventFilters, PropertyOperation, TimeBasis } from "@/lib/types";
import { onlyCameras } from "@/lib/types";

const ALL = "__all";
const PAGE_SIZE = 50;
const FIELDS = ["sessionId", "cameraId", "scenario", "topic", "operation", "from", "to", "timeBasis"] as const;
type Field = (typeof FIELDS)[number];
type Draft = Record<Field, string>;

const fromParams = (p: URLSearchParams): Draft =>
  Object.fromEntries(FIELDS.map((f) => [f, p.get(f) ?? ""])) as Draft;

/** Consulta de eventos com filtros por sessão, câmera, cenário, tópico, operação e período. */
const Events = () => {
  const [params, setParams] = useSearchParams();
  const [draft, setDraft] = useState<Draft>(() => fromParams(params));
  const page = Math.max(1, Number(params.get("page") ?? 1));
  const applied = fromParams(params);

  const sessions = useQuery({ queryKey: ["sessions"], queryFn: collectorApi.sessions });
  const cameras = useQuery({ queryKey: ["cameras"], queryFn: collectorApi.cameras, select: onlyCameras });

  const filters: EventFilters = {
    sessionId: applied.sessionId ? Number(applied.sessionId) : undefined,
    cameraId: applied.cameraId ? Number(applied.cameraId) : undefined,
    scenario: applied.scenario || undefined,
    topic: applied.topic || undefined,
    operation: (applied.operation || undefined) as PropertyOperation | undefined,
    from: applied.from || undefined,
    to: applied.to || undefined,
    timeBasis: (applied.timeBasis || undefined) as TimeBasis | undefined,
    page,
    pageSize: PAGE_SIZE,
  };
  const events = useQuery({ queryKey: ["events", filters], queryFn: () => collectorApi.events(filters), placeholderData: keepPreviousData });

  const set = (field: Field) => (value: string) => setDraft((d) => ({ ...d, [field]: value === ALL ? "" : value }));
  const apply = (nextPage = 1) => {
    const next = new URLSearchParams();
    FIELDS.forEach((f) => draft[f] && next.set(f, draft[f]));
    if (nextPage > 1) next.set("page", String(nextPage));
    setParams(next);
  };
  const goTo = (p: number) => {
    const next = new URLSearchParams(params);
    if (p > 1) next.set("page", String(p)); else next.delete("page");
    setParams(next);
  };

  const totalPages = events.data ? Math.max(1, Math.ceil(events.data.total / PAGE_SIZE)) : 1;

  return (
    <>
      <PageHeader title="Eventos" description="Consulta dos eventos normalizados. Cenário é a chave do tópico do Object Analytics, não a doca. Horários em Brasília." />
      <Card className="mb-4">
        <CardContent className="pt-6">
          <form className="grid gap-4 md:grid-cols-4" onSubmit={(e) => { e.preventDefault(); apply(); }}>
            <div className="space-y-1.5">
              <Label>Sessão</Label>
              <Select value={draft.sessionId || ALL} onValueChange={set("sessionId")}>
                <SelectTrigger><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem value={ALL}>Todas (inclui importações)</SelectItem>
                  {sessions.data?.map((s) => <SelectItem key={s.id} value={String(s.id)}>#{s.id} — {s.cameraName}</SelectItem>)}
                </SelectContent>
              </Select>
            </div>
            <div className="space-y-1.5">
              <Label>Câmera</Label>
              <Select value={draft.cameraId || ALL} onValueChange={set("cameraId")}>
                <SelectTrigger><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem value={ALL}>Todas</SelectItem>
                  {cameras.data?.map((c) => <SelectItem key={c.id} value={String(c.id)}>{c.name}</SelectItem>)}
                </SelectContent>
              </Select>
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="scenario">Cenário</Label>
              <Input id="scenario" placeholder="1, 2… ou ANY" value={draft.scenario} onChange={(e) => set("scenario")(e.target.value)} />
            </div>
            <div className="space-y-1.5">
              <Label>Operação</Label>
              <Select value={draft.operation || ALL} onValueChange={set("operation")}>
                <SelectTrigger><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem value={ALL}>Todas</SelectItem>
                  <SelectItem value="Initialized">Initialized</SelectItem>
                  <SelectItem value="Changed">Changed</SelectItem>
                  <SelectItem value="Deleted">Deleted</SelectItem>
                  <SelectItem value="Absent">Ausente</SelectItem>
                  <SelectItem value="Unknown">Desconhecida</SelectItem>
                </SelectContent>
              </Select>
            </div>
            <div className="space-y-1.5 md:col-span-2">
              <Label htmlFor="topic">Tópico contém</Label>
              <Input id="topic" className="font-mono text-xs" placeholder="EventInterval, Device1Scenario2…" value={draft.topic} onChange={(e) => set("topic")(e.target.value)} />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="from">De</Label>
              <Input id="from" type="datetime-local" value={draft.from} onChange={(e) => set("from")(e.target.value)} />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="to">Até (exclusivo)</Label>
              <Input id="to" type="datetime-local" value={draft.to} onChange={(e) => set("to")(e.target.value)} />
            </div>
            <div className="space-y-1.5">
              <Label>Período por</Label>
              <Select value={draft.timeBasis || "Received"} onValueChange={set("timeBasis")}>
                <SelectTrigger><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem value="Received">Horário de recebimento</SelectItem>
                  <SelectItem value="Camera">Horário informado pela câmera</SelectItem>
                </SelectContent>
              </Select>
            </div>
            <div className="flex items-end gap-2 md:col-span-3">
              <Button type="submit"><Search className="mr-1 h-4 w-4" />Consultar</Button>
              <Button type="button" variant="ghost" onClick={() => { setDraft(fromParams(new URLSearchParams())); setParams(new URLSearchParams()); }}>Limpar filtros</Button>
            </div>
          </form>
        </CardContent>
      </Card>

      {events.isLoading && <Loading />}
      {events.error && <ErrorAlert error={events.error} />}
      {events.data && (
        <Card>
          <CardContent className="pt-6">
            <div className="mb-3 flex items-center justify-between text-sm">
              <div className="flex items-center gap-3">
                <span>{formatNumber(events.data.total)} evento(s)</span>
                <ExportDialog filters={filters} />
              </div>
              <div className="flex items-center gap-2">
                <Button size="icon" variant="outline" disabled={page <= 1} onClick={() => goTo(page - 1)}><ChevronLeft className="h-4 w-4" /></Button>
                <span className="tabular-nums">Página {page} de {totalPages}</span>
                <Button size="icon" variant="outline" disabled={page >= totalPages} onClick={() => goTo(page + 1)}><ChevronRight className="h-4 w-4" /></Button>
              </div>
            </div>
            <EventTable events={events.data.items} />
          </CardContent>
        </Card>
      )}
    </>
  );
};

export default Events;
