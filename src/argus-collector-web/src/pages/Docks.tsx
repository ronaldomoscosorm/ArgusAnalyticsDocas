import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { Link2, Loader2 } from "lucide-react";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ErrorAlert, Loading, PageHeader } from "@/components/common/Feedback";
import { collectorApi } from "@/lib/collectorApi";
import { formatNumber, formatUtcBR } from "@/lib/dateBR";
import type { DockInfo, DockMapping, KnownScenario } from "@/lib/types";
import { onlyCameras } from "@/lib/types";

type Pending = { kind: "end" | "delete"; mapping: DockMapping } | null;

const CreateDialog = ({ cameraId, scenario, onClose }: { cameraId: number; scenario: KnownScenario | null; onClose: () => void }) => {
  const qc = useQueryClient();
  const [dock, setDock] = useState("");
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const [last, setLast] = useState(scenario);
  if (scenario !== last) { setLast(scenario); setDock(""); setFrom(""); setTo(""); }

  const create = useMutation({
    mutationFn: () => collectorApi.createDockMapping({
      cameraId, scenarioKey: scenario!.scenarioKey, dockCode: dock.trim(), validFrom: from || undefined, validTo: to || undefined,
    }),
    onSuccess: (m) => {
      toast.success(`Cenário ${m.scenarioKey} vinculado à doca ${m.dockCode}.`);
      qc.invalidateQueries({ queryKey: ["docks"] });
      onClose();
    },
  });

  return (
    <Dialog open={!!scenario} onOpenChange={(v) => !v && onClose()}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>Vincular cenário {scenario?.scenarioKey} a uma doca</DialogTitle>
          <DialogDescription>
            {scenario?.declaredNames.length ? `Declarado pela câmera como: ${scenario.declaredNames.join(", ")}. ` : ""}
            Confira na configuração do Object Analytics qual área este cenário cobre; o número do cenário não indica a doca.
          </DialogDescription>
        </DialogHeader>
        <div className="space-y-4">
          <div className="space-y-1.5"><Label htmlFor="dock">Doca</Label><Input id="dock" placeholder="D03" maxLength={50} value={dock} onChange={(e) => setDock(e.target.value)} /></div>
          <div className="grid grid-cols-2 gap-4">
            <div className="space-y-1.5">
              <Label htmlFor="from">Válido a partir de</Label>
              <Input id="from" type="datetime-local" value={from} onChange={(e) => setFrom(e.target.value)} />
              <p className="text-xs text-muted-foreground">Vazio = agora. Pode ser no passado para interpretar eventos já coletados.</p>
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="to">Até (opcional)</Label>
              <Input id="to" type="datetime-local" value={to} onChange={(e) => setTo(e.target.value)} />
              <p className="text-xs text-muted-foreground">Vazio = vigente até ser encerrado.</p>
            </div>
          </div>
          {create.error && <ErrorAlert error={create.error} title="Vínculo não criado" />}
        </div>
        <DialogFooter>
          <Button variant="ghost" onClick={onClose}>Cancelar</Button>
          <Button disabled={!dock.trim() || create.isPending} onClick={() => create.mutate()}>
            {create.isPending && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}Vincular
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};

const DockList = () => {
  const qc = useQueryClient();
  const docks = useQuery({ queryKey: ["docks", "list"], queryFn: collectorApi.docks });
  const toggle = useMutation({
    mutationFn: (d: DockInfo) => collectorApi.setDockEnabled(d.dockCode, !d.enabled),
    onSuccess: (d) => {
      toast.success(d.enabled ? `Doca ${d.dockCode} ativada.` : `Doca ${d.dockCode} desativada.`);
      qc.invalidateQueries({ queryKey: ["docks"] });
    },
  });

  return (
    <Card className="mb-6">
      <CardHeader>
        <CardTitle className="text-base">Docas</CardTitle>
        <CardDescription>
          Doca desativada não gera alertas e aparece como desativada nos painéis. Eventos e permanências continuam sendo gravados.
        </CardDescription>
      </CardHeader>
      <CardContent>
        {docks.isLoading && <Loading />}
        {docks.error && <ErrorAlert error={docks.error} />}
        {toggle.error && <ErrorAlert error={toggle.error} title="Situação não alterada" />}
        {docks.data && (
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>Doca</TableHead>
                <TableHead>Cenários vigentes</TableHead>
                <TableHead>Situação</TableHead>
                <TableHead>Alterada em</TableHead>
                <TableHead className="text-right" />
              </TableRow>
            </TableHeader>
            <TableBody>
              {docks.data.length === 0 && (
                <TableRow><TableCell colSpan={5} className="py-6 text-center text-muted-foreground">Nenhuma doca. Vincule um cenário abaixo.</TableCell></TableRow>
              )}
              {docks.data.map((d) => (
                <TableRow key={d.dockCode}>
                  <TableCell className="font-medium">{d.dockCode}</TableCell>
                  <TableCell className="font-mono text-sm">{d.scenarios.join(", ") || <span className="font-sans text-muted-foreground">nenhum</span>}</TableCell>
                  <TableCell>{d.enabled ? <Badge>ativa</Badge> : <Badge variant="outline">desativada</Badge>}</TableCell>
                  <TableCell className="whitespace-nowrap">{d.updatedAtUtc ? formatUtcBR(d.updatedAtUtc) : "—"}</TableCell>
                  <TableCell className="text-right">
                    <Button size="sm" variant={d.enabled ? "outline" : "default"} disabled={toggle.isPending} onClick={() => toggle.mutate(d)}>
                      {toggle.isPending && toggle.variables?.dockCode === d.dockCode && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}
                      {d.enabled ? "Desativar" : "Ativar"}
                    </Button>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
      </CardContent>
    </Card>
  );
};

/** Vínculos cenário → doca cadastrados pelo usuário, com vigência. */
const Docks = () => {
  const qc = useQueryClient();
  const cameras = useQuery({ queryKey: ["cameras"], queryFn: collectorApi.cameras, select: onlyCameras });
  const [cameraId, setCameraId] = useState<string>("");
  const selected = cameraId || (cameras.data?.length === 1 ? String(cameras.data[0].id) : "");
  const id = Number(selected);

  const scenarios = useQuery({ queryKey: ["docks", "scenarios", id], queryFn: () => collectorApi.cameraScenarios(id), enabled: !!selected });
  const mappings = useQuery({ queryKey: ["docks", "mappings", id], queryFn: () => collectorApi.dockMappings(id), enabled: !!selected });
  const [linking, setLinking] = useState<KnownScenario | null>(null);
  const [manualKey, setManualKey] = useState("");
  const [pending, setPending] = useState<Pending>(null);

  const act = useMutation({
    mutationFn: (p: NonNullable<Pending>) => p.kind === "end" ? collectorApi.endDockMapping(p.mapping.id) : collectorApi.deleteDockMapping(p.mapping.id),
    onSuccess: (_, p) => {
      toast.success(p.kind === "end" ? "Vínculo encerrado." : "Vínculo excluído.");
      qc.invalidateQueries({ queryKey: ["docks"] });
      setPending(null);
    },
  });

  if (cameras.isLoading) return <Loading />;
  if (cameras.error) return <ErrorAlert error={cameras.error} />;

  return (
    <>
      <PageHeader title="Mapeamento de docas"
        description="Vínculo entre cenário do Object Analytics e doca, cadastrado por você. Nada é deduzido: cenário 1 não é a doca 1." />
      <DockList />
      <div className="mb-4 max-w-sm space-y-1.5">
        <Label>Câmera</Label>
        <Select value={selected} onValueChange={setCameraId}>
          <SelectTrigger><SelectValue placeholder="Selecione" /></SelectTrigger>
          <SelectContent>{cameras.data?.map((c) => <SelectItem key={c.id} value={String(c.id)}>{c.name} ({c.host})</SelectItem>)}</SelectContent>
        </Select>
      </div>

      {selected && (
        <div className="space-y-6">
          <Card>
            <CardHeader>
              <CardTitle className="text-base">Cenários da câmera</CardTitle>
              <CardDescription>Cenários vistos nos eventos gravados e nomes declarados pela câmera. A doca exibida é a do vínculo vigente agora.</CardDescription>
            </CardHeader>
            <CardContent>
              {scenarios.isLoading && <Loading />}
              {scenarios.error && <ErrorAlert error={scenarios.error} />}
              {scenarios.data && (
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Cenário</TableHead>
                      <TableHead>Nome declarado</TableHead>
                      <TableHead className="text-right">Eventos</TableHead>
                      <TableHead>Último recebido</TableHead>
                      <TableHead>Doca agora</TableHead>
                      <TableHead className="text-right" />
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {scenarios.data.length === 0 && (
                      <TableRow><TableCell colSpan={6} className="py-6 text-center text-muted-foreground">Nenhum cenário conhecido ainda. Faça uma coleta ou consulte os eventos declarados, ou informe o número abaixo.</TableCell></TableRow>
                    )}
                    {scenarios.data.map((s) => (
                      <TableRow key={s.scenarioKey}>
                        <TableCell className="font-mono">{s.scenarioKey}</TableCell>
                        <TableCell className="text-sm">{s.declaredNames.join(", ") || <span className="text-muted-foreground">—</span>}</TableCell>
                        <TableCell className="text-right tabular-nums">{formatNumber(s.eventCount)}</TableCell>
                        <TableCell className="whitespace-nowrap">{formatUtcBR(s.lastSeenUtc)}</TableCell>
                        <TableCell>{s.mappable ? (s.currentDockCode ?? <span className="text-muted-foreground">sem vínculo</span>) : <span className="text-xs text-muted-foreground">{s.scenarioKey === "ANY" ? "agregado de todos os cenários — não é doca" : "contagem de cruzamentos — veja em Analíticos"}</span>}</TableCell>
                        <TableCell className="text-right">
                          {s.mappable && !s.currentDockCode && (
                            <Button size="sm" variant="outline" onClick={() => setLinking(s)}><Link2 className="mr-1 h-4 w-4" />Vincular</Button>
                          )}
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              )}
              <div className="mt-4 flex items-end gap-2">
                <div className="space-y-1.5">
                  <Label htmlFor="manual">Outro cenário (número)</Label>
                  <Input id="manual" className="w-32" inputMode="numeric" value={manualKey} onChange={(e) => setManualKey(e.target.value.replace(/\D/g, ""))} />
                </div>
                <Button variant="outline" disabled={!manualKey} onClick={() => setLinking({ scenarioKey: manualKey, declaredNames: [], eventCount: 0, lastSeenUtc: null, mappable: true, currentDockCode: null, scenarioType: null })}>
                  Vincular
                </Button>
              </div>
            </CardContent>
          </Card>

          <Card>
            <CardHeader>
              <CardTitle className="text-base">Histórico de vínculos</CardTitle>
              <CardDescription>
                Cada evento usa o vínculo vigente no horário informado pela câmera (sem ele, o de recebimento). Para trocar a doca,
                encerre o vínculo e crie outro: os eventos antigos mantêm a doca da época.
              </CardDescription>
            </CardHeader>
            <CardContent>
              {mappings.isLoading && <Loading />}
              {mappings.error && <ErrorAlert error={mappings.error} />}
              {mappings.data && (
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Cenário</TableHead>
                      <TableHead>Doca</TableHead>
                      <TableHead>Início</TableHead>
                      <TableHead>Fim</TableHead>
                      <TableHead>Situação</TableHead>
                      <TableHead className="text-right">Ações</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {mappings.data.length === 0 && (
                      <TableRow><TableCell colSpan={6} className="py-6 text-center text-muted-foreground">Nenhum vínculo cadastrado. Eventos aparecem sem doca.</TableCell></TableRow>
                    )}
                    {mappings.data.map((m) => (
                      <TableRow key={m.id}>
                        <TableCell className="font-mono">{m.scenarioKey}</TableCell>
                        <TableCell className="font-medium">{m.dockCode}</TableCell>
                        <TableCell className="whitespace-nowrap">{formatUtcBR(m.validFromUtc)}</TableCell>
                        <TableCell className="whitespace-nowrap">{m.validToUtc ? formatUtcBR(m.validToUtc) : "—"}</TableCell>
                        <TableCell>
                          {m.active ? <Badge>vigente</Badge>
                            : m.validToUtc && new Date(m.validToUtc) <= new Date() ? <Badge variant="outline">encerrado</Badge>
                            : <Badge variant="secondary">futuro</Badge>}
                        </TableCell>
                        <TableCell className="text-right">
                          <div className="flex justify-end gap-2">
                            {!m.validToUtc && <Button size="sm" variant="outline" onClick={() => setPending({ kind: "end", mapping: m })}>Encerrar</Button>}
                            <Button size="sm" variant="ghost" className="text-destructive" onClick={() => setPending({ kind: "delete", mapping: m })}>Excluir</Button>
                          </div>
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              )}
            </CardContent>
          </Card>
        </div>
      )}

      <CreateDialog cameraId={id} scenario={linking} onClose={() => setLinking(null)} />

      <Dialog open={!!pending} onOpenChange={(v) => !v && setPending(null)}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>{pending?.kind === "end" ? "Encerrar vínculo" : "Excluir vínculo"}</DialogTitle>
            <DialogDescription>
              Cenário {pending?.mapping.scenarioKey} → doca {pending?.mapping.dockCode}, desde {formatUtcBR(pending?.mapping.validFromUtc ?? null)}.
            </DialogDescription>
          </DialogHeader>
          <Alert variant={pending?.kind === "delete" ? "destructive" : "default"}>
            <AlertDescription>
              {pending?.kind === "end"
                ? "A vigência termina agora. Eventos anteriores continuam associados a esta doca."
                : "Use só para vínculo cadastrado por engano. Os eventos desse período deixam de mostrar esta doca; nenhum evento é apagado."}
            </AlertDescription>
          </Alert>
          {act.error && <ErrorAlert error={act.error} />}
          <DialogFooter>
            <Button variant="ghost" onClick={() => setPending(null)}>Cancelar</Button>
            <Button variant={pending?.kind === "delete" ? "destructive" : "default"} disabled={act.isPending} onClick={() => pending && act.mutate(pending)}>
              {act.isPending && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}{pending?.kind === "end" ? "Encerrar agora" : "Excluir"}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </>
  );
};

export default Docks;
