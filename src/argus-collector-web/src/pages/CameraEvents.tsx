import { useMemo, useState } from "react";
import { Link, useParams } from "react-router-dom";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { ArrowLeft, FileDown, Loader2, RefreshCw } from "lucide-react";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ErrorAlert, Loading, PageHeader } from "@/components/common/Feedback";
import { collectorApi } from "@/lib/collectorApi";
import { formatUtcBR } from "@/lib/dateBR";
import type { DeclaredItem, DiscoveryOutcome, EventDiscoveryResult } from "@/lib/types";
import { onlyCameras } from "@/lib/types";

const outcomeTitle: Record<DiscoveryOutcome, string> = {
  Ok: "Consulta concluída",
  NetworkFailure: "Falha de rede",
  CertificateRejected: "Certificado rejeitado",
  AuthenticationFailure: "Falha de autenticação",
  ApiNotSupported: "API não suportada",
  InvalidResponse: "Resposta inválida",
};

const Items = ({ label, items }: { label: string; items: DeclaredItem[] }) =>
  items.length === 0 ? null : (
    <div className="text-xs">
      <span className="text-muted-foreground">{label}: </span>
      {items.map((i) => (
        <span key={i.name} className="mr-2 inline-block font-mono">
          {i.name}
          <span className="text-muted-foreground">{i.type ? ` (${i.type.replace("xsd:", "")})` : ""}{i.isPropertyState ? " · estado" : ""}</span>
          {i.values.length > 0 && <span className="text-muted-foreground"> = {i.values.map((v) => v.userString ? `${v.value} "${v.userString}"` : v.value).join(", ")}</span>}
        </span>
      ))}
    </div>
  );

/** Eventos declarados pela câmera (GetEventInstances), para montar filtros com tópicos que existem. */
const CameraEvents = () => {
  const id = Number(useParams().id);
  const qc = useQueryClient();
  const [search, setSearch] = useState("");
  const [last, setLast] = useState<EventDiscoveryResult | null>(null);

  const cameras = useQuery({ queryKey: ["cameras"], queryFn: collectorApi.cameras, select: onlyCameras });
  const declarations = useQuery({ queryKey: ["event-declarations", id], queryFn: () => collectorApi.eventDeclarations(id) });
  const discover = useMutation({
    mutationFn: () => collectorApi.discoverEvents(id),
    onSuccess: (r) => {
      setLast(r);
      qc.invalidateQueries({ queryKey: ["event-declarations", id] });
    },
  });

  const camera = cameras.data?.find((c) => c.id === id);
  const set = declarations.data;
  const filtered = useMemo(() => {
    const q = search.trim().toLowerCase();
    return (set?.declarations ?? []).filter((d) => !q || d.topic.toLowerCase().includes(q) || d.niceName?.toLowerCase().includes(q));
  }, [set, search]);

  return (
    <>
      <Link to="/cameras" className="mb-2 inline-flex items-center gap-1 text-sm text-muted-foreground hover:underline"><ArrowLeft className="h-4 w-4" />Câmeras</Link>
      <PageHeader title={`Eventos declarados — ${camera?.name ?? `câmera ${id}`}`}
        description="Tópicos que a câmera informa ter (GetEventInstances). Use-os para montar os filtros da coleta; nomes variam por modelo e firmware."
        actions={
          <Button onClick={() => discover.mutate()} disabled={discover.isPending}>
            {discover.isPending ? <Loader2 className="mr-1 h-4 w-4 animate-spin" /> : <RefreshCw className="mr-1 h-4 w-4" />}Consultar câmera
          </Button>
        } />

      {discover.error && <ErrorAlert error={discover.error} />}
      {last && (
        <Alert variant={last.outcome === "Ok" ? "default" : "destructive"} className="mb-4">
          <AlertTitle>{outcomeTitle[last.outcome]}</AlertTitle>
          <AlertDescription>
            {last.message}
            {last.outcome !== "Ok" && set && " A última descoberta gravada continua valendo."}
            {last.outcome === "CertificateRejected" && <> <Link className="underline" to="/cameras">Ver certificado da câmera</Link></>}
          </AlertDescription>
        </Alert>
      )}

      {declarations.isLoading && <Loading />}
      {declarations.error && <ErrorAlert error={declarations.error} />}
      {declarations.isSuccess && !set && (
        <Card><CardContent className="py-10 text-center text-sm text-muted-foreground">
          Esta câmera ainda não foi consultada. Sem a descoberta, os filtros de tópico não podem ser conferidos.
        </CardContent></Card>
      )}
      {set && (
        <Card>
          <CardHeader className="flex flex-row items-start justify-between gap-4 space-y-0">
            <div>
              <CardTitle className="text-base">{set.declarations.length} tópico(s)</CardTitle>
              <CardDescription>
                Descoberto em {formatUtcBR(set.discoveredAtUtc)} · confirmado em {formatUtcBR(set.lastConfirmedAtUtc)} · SHA-256 <span className="font-mono">{set.sha256.slice(0, 12)}…</span>
              </CardDescription>
            </div>
            <Button asChild size="sm" variant="outline">
              <a href={collectorApi.eventDeclarationsRawUrl(id, set.snapshotId)} download><FileDown className="mr-1 h-4 w-4" />Resposta original</a>
            </Button>
          </CardHeader>
          <CardContent>
            <Input className="mb-3 max-w-sm" placeholder="Filtrar por tópico ou nome" value={search} onChange={(e) => setSearch(e.target.value)} />
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>Evento</TableHead>
                  <TableHead>Filtro (eventtopic)</TableHead>
                  <TableHead>Tipo</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {filtered.map((d) => (
                  <TableRow key={d.topic}>
                    <TableCell className="align-top">
                      <div className="font-medium">{d.niceName ?? <span className="text-muted-foreground">sem nome amigável</span>}</div>
                      <div className="mb-1 break-all font-mono text-xs text-muted-foreground">{d.topic}</div>
                      <Items label="Source" items={d.source} />
                      <Items label="Key" items={d.key} />
                      <Items label="Data" items={d.data} />
                    </TableCell>
                    <TableCell className="break-all align-top font-mono text-xs">{d.filterExpression ?? <span className="text-amber-700">namespace sem prefixo de filtro</span>}</TableCell>
                    <TableCell className="align-top">
                      {d.isProperty ? <Badge variant="secondary">com estado</Badge> : <Badge variant="outline">pontual</Badge>}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
            <p className="mt-3 text-xs text-muted-foreground">
              "Com estado": a câmera envia Initialized ao assinar e Changed a cada mudança; Initialized não é um novo acontecimento.
            </p>
          </CardContent>
        </Card>
      )}
    </>
  );
};

export default CameraEvents;
