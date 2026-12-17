import { useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { Controller, useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { Link2, Loader2, RefreshCw, Trash2 } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Checkbox } from "@/components/ui/checkbox";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ErrorAlert, Loading, PageHeader } from "@/components/common/Feedback";
import { usePlateActions, usePlateAreas, usePlateLinks, usePlateReads } from "@/hooks/usePlates";
import { collectorApi } from "@/lib/collectorApi";
import { formatNumber, formatUtcBR, localInputHoursAgo } from "@/lib/dateBR";
import type { PlateDockLink, PlateReadFilters } from "@/lib/types";
import { onlyCameras } from "@/lib/types";

const ALL = "all";
const ANY_AREA = "any";

/** Vínculo câmera com LPV → doca. Área vazia ("qualquer") vale para todas as áreas da câmera. */
const plateLinkSchema = z.object({
  cameraId: z.string().min(1, "Escolha a câmera com o LPV."),
  area: z.string(),
  dockCode: z.string().trim().min(1, "Escolha a doca.").max(50),
  startCapture: z.boolean(),
});
type PlateLinkForm = z.infer<typeof plateLinkSchema>;

const FieldError = ({ message }: { message?: string }) => (message ? <p className="text-xs text-destructive">{message}</p> : null);

/** Cadastro e lista dos vínculos câmera com LPV → doca. */
const LinksCard = () => {
  const cameras = useQuery({ queryKey: ["cameras"], queryFn: collectorApi.cameras, select: onlyCameras });
  const docks = useQuery({ queryKey: ["docks", "list"], queryFn: collectorApi.docks });
  const links = usePlateLinks();
  const actions = usePlateActions();
  const [pending, setPending] = useState<{ kind: "end" | "delete"; link: PlateDockLink } | null>(null);

  const form = useForm<PlateLinkForm>({
    resolver: zodResolver(plateLinkSchema),
    defaultValues: { cameraId: "", area: ANY_AREA, dockCode: "", startCapture: true },
  });
  const cameraId = form.watch("cameraId");
  const areas = usePlateAreas(cameraId ? Number(cameraId) : null);
  const errors = form.formState.errors;

  const submit = form.handleSubmit((v) => actions.createLink.mutate(
    { cameraId: Number(v.cameraId), area: v.area === ANY_AREA ? undefined : v.area, dockCode: v.dockCode, startCapture: v.startCapture },
    { onSuccess: () => form.reset({ ...v, dockCode: "" }) },
  ));

  const confirm = () => {
    if (!pending) return;
    const action = pending.kind === "end" ? actions.endLink : actions.deleteLink;
    action.mutate(pending.link.id, { onSettled: () => setPending(null) });
  };

  if (cameras.isLoading || docks.isLoading || links.isLoading) return <Loading />;
  if (cameras.error || docks.error || links.error) return <ErrorAlert error={cameras.error ?? docks.error ?? links.error} />;
  const cameraName = (id: number) => cameras.data?.find((c) => c.id === id)?.name ?? `Câmera ${id}`;
  const confirming = actions.endLink.isPending || actions.deleteLink.isPending;

  return (
    <Card className="mb-6">
      <CardHeader>
        <CardTitle className="text-base">Placas ligadas às docas</CardTitle>
        <CardDescription>
          Sem vínculo, a placa fica registrada como avulsa. Com vínculo, a placa lida pela câmera (e área) entra na permanência da doca e, se marcado,
          a coleta das câmeras da doca começa quando elas estiverem sem coleta. A doca precisa ter cenário vinculado em Docas.
        </CardDescription>
      </CardHeader>
      <CardContent>
        <form className="grid gap-4 md:grid-cols-5" onSubmit={submit} noValidate>
          <div className="space-y-1.5">
            <Label htmlFor="link-camera">Câmera com LPV</Label>
            <Controller control={form.control} name="cameraId" render={({ field }) => (
              <Select value={field.value} onValueChange={(v) => { field.onChange(v); form.setValue("area", ANY_AREA); }}>
                <SelectTrigger id="link-camera"><SelectValue placeholder="Escolha" /></SelectTrigger>
                <SelectContent>{cameras.data?.map((c) => <SelectItem key={c.id} value={String(c.id)}>{c.name}</SelectItem>)}</SelectContent>
              </Select>
            )} />
            <FieldError message={errors.cameraId?.message} />
          </div>
          <div className="space-y-1.5">
            <Label htmlFor="link-area">Área</Label>
            <Controller control={form.control} name="area" render={({ field }) => (
              <Select value={field.value} onValueChange={field.onChange} disabled={!cameraId}>
                <SelectTrigger id="link-area"><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem value={ANY_AREA}>Qualquer área</SelectItem>
                  {areas.data?.map((a) => <SelectItem key={a} value={a}>{a}</SelectItem>)}
                </SelectContent>
              </Select>
            )} />
            <p className="text-xs text-muted-foreground">As áreas aparecem depois das primeiras leituras.</p>
          </div>
          <div className="space-y-1.5">
            <Label htmlFor="link-dock">Doca</Label>
            <Controller control={form.control} name="dockCode" render={({ field }) => (
              <Select value={field.value} onValueChange={field.onChange}>
                <SelectTrigger id="link-dock"><SelectValue placeholder="Escolha" /></SelectTrigger>
                <SelectContent>{docks.data?.map((d) => <SelectItem key={d.dockCode} value={d.dockCode}>{d.dockCode}</SelectItem>)}</SelectContent>
              </Select>
            )} />
            <FieldError message={errors.dockCode?.message} />
          </div>
          <div className="flex items-center gap-2 pt-7">
            <Controller control={form.control} name="startCapture" render={({ field }) => (
              <Checkbox id="link-start" checked={field.value} onCheckedChange={(v) => field.onChange(v === true)} />
            )} />
            <Label htmlFor="link-start">Iniciar a coleta da doca</Label>
          </div>
          <div className="pt-6">
            <Button type="submit" disabled={actions.createLink.isPending}>
              {actions.createLink.isPending ? <Loader2 className="mr-1 h-4 w-4 animate-spin" /> : <Link2 className="mr-1 h-4 w-4" />}Ligar à doca
            </Button>
          </div>
        </form>

        <Table className="mt-6">
          <TableHeader>
            <TableRow>
              <TableHead>Câmera</TableHead>
              <TableHead>Área</TableHead>
              <TableHead>Doca</TableHead>
              <TableHead>Inicia coleta</TableHead>
              <TableHead>Vigência</TableHead>
              <TableHead className="text-right">Ações</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {links.data?.length === 0 && (
              <TableRow><TableCell colSpan={6} className="py-6 text-center text-muted-foreground">Nenhum vínculo: todas as placas são avulsas.</TableCell></TableRow>
            )}
            {links.data?.map((l) => (
              <TableRow key={l.id}>
                <TableCell>{cameraName(l.cameraId)}</TableCell>
                <TableCell>{l.area ?? <span className="text-muted-foreground">qualquer</span>}</TableCell>
                <TableCell className="font-medium">{l.dockCode}</TableCell>
                <TableCell>
                  <Checkbox checked={l.startCapture} disabled={!l.active || actions.setStartCapture.isPending}
                    onCheckedChange={(v) => actions.setStartCapture.mutate({ id: l.id, value: v === true })} aria-label={`Iniciar a coleta da doca ${l.dockCode}`} />
                </TableCell>
                <TableCell className="whitespace-nowrap">
                  {formatUtcBR(l.validFromUtc)} {l.validToUtc ? `a ${formatUtcBR(l.validToUtc)}` : ""}
                  {l.active ? <Badge className="ml-2">vigente</Badge> : <Badge variant="outline" className="ml-2">encerrado</Badge>}
                </TableCell>
                <TableCell className="space-x-2 whitespace-nowrap text-right">
                  {l.active && <Button size="sm" variant="outline" onClick={() => setPending({ kind: "end", link: l })}>Encerrar</Button>}
                  <Button size="sm" variant="ghost" className="text-destructive" onClick={() => setPending({ kind: "delete", link: l })}
                    aria-label={`Excluir o vínculo da doca ${l.dockCode}`}><Trash2 className="h-4 w-4" /></Button>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </CardContent>

      <Dialog open={pending !== null} onOpenChange={(open) => { if (!open && !confirming) setPending(null); }}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>{pending?.kind === "end" ? "Encerrar vínculo" : "Excluir vínculo"}</DialogTitle>
            <DialogDescription>
              {pending?.kind === "end"
                ? `As leituras a partir de agora deixam de ir para a doca ${pending.link.dockCode}. As anteriores continuam com ela.`
                : `Use só para vínculo cadastrado por engano: as leituras dele voltam a ser avulsas e saem das permanências da doca ${pending?.link.dockCode ?? ""}.`}
            </DialogDescription>
          </DialogHeader>
          <DialogFooter>
            <Button variant="outline" onClick={() => setPending(null)} disabled={confirming}>Cancelar</Button>
            <Button variant={pending?.kind === "delete" ? "destructive" : "default"} onClick={confirm} disabled={confirming}>
              {confirming && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}{pending?.kind === "end" ? "Encerrar agora" : "Excluir"}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </Card>
  );
};

/** Leituras de placa do AXIS License Plate Verifier. */
const Plates = () => {
  const cameras = useQuery({ queryKey: ["cameras"], queryFn: collectorApi.cameras, select: onlyCameras });
  const { backfill } = usePlateActions();
  const [cameraId, setCameraId] = useState(ALL);
  const [linked, setLinked] = useState(ALL);
  const [plate, setPlate] = useState("");
  const [from, setFrom] = useState(() => localInputHoursAgo(24));
  const [to, setTo] = useState("");
  const [filters, setFilters] = useState<PlateReadFilters>(() => ({ from: localInputHoursAgo(24) }));
  const reads = usePlateReads(filters);

  const search = () => setFilters({
    from: from || undefined,
    to: to || undefined,
    cameraId: cameraId === ALL ? undefined : Number(cameraId),
    plate: plate.trim() || undefined,
    linked: linked === ALL ? undefined : linked === "yes",
  });

  return (
    <>
      <PageHeader title="Placas"
        description="Leituras do AXIS License Plate Verifier recebidas no stream de eventos. A coleta da câmera com o LPV precisa receber o tópico do aplicativo: sem filtro de tópico, ou com o tópico do LPV no filtro."
        actions={<Button variant="outline" onClick={() => backfill.mutate()} disabled={backfill.isPending}>
          {backfill.isPending ? <Loader2 className="mr-1 h-4 w-4 animate-spin" /> : <RefreshCw className="mr-1 h-4 w-4" />}Separar placas dos eventos gravados
        </Button>} />

      <LinksCard />

      <Card>
        <CardHeader>
          <CardTitle className="text-base">Leituras</CardTitle>
          <CardDescription>
            Cada evento do LPV é uma linha: nova leitura, correção e saída do veículo podem aparecer para o mesmo veículo. Atualiza a cada 10 s.
          </CardDescription>
        </CardHeader>
        <CardContent>
          <form className="grid gap-4 md:grid-cols-3 lg:grid-cols-6" onSubmit={(e) => { e.preventDefault(); search(); }}>
            <div className="space-y-1.5">
              <Label htmlFor="filter-camera">Câmera</Label>
              <Select value={cameraId} onValueChange={setCameraId}>
                <SelectTrigger id="filter-camera"><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem value={ALL}>Todas</SelectItem>
                  {cameras.data?.map((c) => <SelectItem key={c.id} value={String(c.id)}>{c.name}</SelectItem>)}
                </SelectContent>
              </Select>
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="filter-linked">Tipo</Label>
              <Select value={linked} onValueChange={setLinked}>
                <SelectTrigger id="filter-linked"><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem value={ALL}>Todas</SelectItem>
                  <SelectItem value="yes">Ligadas a docas</SelectItem>
                  <SelectItem value="no">Avulsas</SelectItem>
                </SelectContent>
              </Select>
            </div>
            <div className="space-y-1.5"><Label htmlFor="plate">Placa</Label><Input id="plate" placeholder="ex.: ABC1D23" value={plate} onChange={(e) => setPlate(e.target.value)} /></div>
            <div className="space-y-1.5"><Label htmlFor="from">De</Label><Input id="from" type="datetime-local" value={from} onChange={(e) => setFrom(e.target.value)} /></div>
            <div className="space-y-1.5"><Label htmlFor="to">Até</Label><Input id="to" type="datetime-local" value={to} onChange={(e) => setTo(e.target.value)} /><p className="text-xs text-muted-foreground">Vazio = agora.</p></div>
            <div className="pt-6"><Button type="submit" disabled={reads.isFetching}>Buscar</Button></div>
          </form>

          {reads.error && <div className="mt-4"><ErrorAlert error={reads.error} title="Busca não realizada" /></div>}
          {reads.isLoading && <Loading />}
          {reads.data && (
            <>
              <p className="mt-4 text-sm text-muted-foreground">
                {formatNumber(reads.data.total)} leitura(s){reads.data.total > reads.data.reads.length ? `; mostrando as ${formatNumber(reads.data.reads.length)} mais recentes` : ""}.
              </p>
              <Table className="mt-2">
                <TableHeader>
                  <TableRow>
                    <TableHead>Horário</TableHead>
                    <TableHead>Placa</TableHead>
                    <TableHead>Câmera</TableHead>
                    <TableHead>Área</TableHead>
                    <TableHead>Doca</TableHead>
                    <TableHead>Direção</TableHead>
                    <TableHead>Lista</TableHead>
                    <TableHead>Evento</TableHead>
                    <TableHead className="text-right">Confiança</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {reads.data.reads.length === 0 && (
                    <TableRow><TableCell colSpan={9} className="py-6 text-center text-muted-foreground">
                      Nenhuma leitura no período. Confira se o LPV está ativo e se a coleta da câmera recebe o tópico do aplicativo.
                    </TableCell></TableRow>
                  )}
                  {reads.data.reads.map((r) => (
                    <TableRow key={r.id}>
                      <TableCell className="whitespace-nowrap">{formatUtcBR(r.timeUtc)}</TableCell>
                      <TableCell className="font-mono font-medium">{r.plate}{r.country && <span className="ml-1 font-sans text-xs text-muted-foreground">{r.country}</span>}</TableCell>
                      <TableCell>{r.cameraName ?? "—"}</TableCell>
                      <TableCell>{r.area ?? "—"}</TableCell>
                      <TableCell>{r.dockCode ? <Badge>{r.dockCode}</Badge> : <span className="text-muted-foreground">avulsa</span>}</TableCell>
                      <TableCell>{r.direction ?? "—"}</TableCell>
                      <TableCell>{r.listName ?? "—"}</TableCell>
                      <TableCell>{r.eventType ?? "—"}</TableCell>
                      <TableCell className="text-right tabular-nums">{r.confidence == null ? "—" : r.confidence.toLocaleString("pt-BR", { maximumFractionDigits: 2 })}</TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </>
          )}
        </CardContent>
      </Card>
    </>
  );
};

export default Plates;
