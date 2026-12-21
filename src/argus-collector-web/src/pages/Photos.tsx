import { useEffect, useState } from "react";
import { Controller, useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { AlertTriangle, Camera, Loader2, Settings2, Trash2 } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Checkbox } from "@/components/ui/checkbox";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ErrorAlert, Loading, PageHeader } from "@/components/common/Feedback";
import { usePhotoActions, usePhotos, useStayPhotos } from "@/hooks/usePhotos";
import { collectorApi } from "@/lib/collectorApi";
import { formatBytes, formatDuration, formatNumber, formatUtcBR } from "@/lib/dateBR";
import type { DockPhotoView, PhotoOverview, StayPhotoKind, StayPhotoSetView, StayPhotoView } from "@/lib/types";

const states: Record<DockPhotoView["state"], { label: string; variant: "default" | "destructive" | "outline" | "secondary" }> = {
  Disabled: { label: "desligado", variant: "outline" },
  Idle: { label: "aguardando caminhão", variant: "secondary" },
  Capturing: { label: "tirando fotos", variant: "default" },
  Failed: { label: "com falha", variant: "destructive" },
};

const kinds: Record<StayPhotoKind, string> = { Pending: "Em andamento", Entry: "Entrada", Exit: "Saída", Suspect: "Possível troca" };

const ALL = "__all__";

const schema = z.object({ cameraId: z.string().min(1, "Escolha a câmera."), enabled: z.boolean() });
type Form = z.infer<typeof schema>;

const FieldError = ({ message }: { message?: string }) => (message ? <p className="text-xs text-destructive">{message}</p> : null);

const PhotoForm = ({ dock, overview, onClose }: { dock: DockPhotoView; overview: PhotoOverview; onClose: () => void }) => {
  const actions = usePhotoActions();
  const form = useForm<Form>({
    resolver: zodResolver(schema),
    defaultValues: { cameraId: String(dock.options?.cameraId ?? overview.cameras[0]?.cameraId ?? ""), enabled: dock.options?.enabled ?? true },
  });
  const errors = form.formState.errors;
  const submit = form.handleSubmit((v) => actions.save.mutate({ dockCode: dock.dockCode, cameraId: Number(v.cameraId), enabled: v.enabled }, { onSuccess: onClose }));

  return (
    <form className="space-y-4" onSubmit={submit} noValidate>
      <div className="space-y-1.5">
        <Label htmlFor="photo-camera">Câmera</Label>
        <Controller control={form.control} name="cameraId" render={({ field }) => (
          <Select value={field.value} onValueChange={field.onChange}>
            <SelectTrigger id="photo-camera"><SelectValue placeholder="Escolha" /></SelectTrigger>
            <SelectContent>{overview.cameras.map((c) => <SelectItem key={c.cameraId} value={String(c.cameraId)}>{c.name} ({c.host})</SelectItem>)}</SelectContent>
          </Select>
        )} />
        <FieldError message={errors.cameraId?.message} />
        {!errors.cameraId && <p className="text-xs text-muted-foreground">Normalmente a própria câmera da doca, já cadastrada com credencial.</p>}
      </div>
      <div className="flex items-center gap-2">
        <Controller control={form.control} name="enabled" render={({ field }) => (
          <Checkbox id="photo-enabled" checked={field.value} onCheckedChange={(v) => field.onChange(v === true)} />
        )} />
        <Label htmlFor="photo-enabled">Tirar fotos enquanto houver caminhão na doca</Label>
      </div>
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onClose}>Cancelar</Button>
        <Button type="submit" disabled={actions.save.isPending}>
          {actions.save.isPending && <Loader2 className="mr-2 h-4 w-4 animate-spin" />} Salvar
        </Button>
      </DialogFooter>
    </form>
  );
};

const Thumb = ({ photo, onOpen }: { photo: StayPhotoView; onOpen: (p: StayPhotoView) => void }) => (
  <button type="button" onClick={() => onOpen(photo)} className="group w-44 shrink-0 text-left" aria-label={`Abrir foto: ${photo.note ?? kinds[photo.kind]}`}>
    <img src={collectorApi.photoUrl(photo.id)} alt={photo.note ?? kinds[photo.kind]} loading="lazy"
      className={`aspect-video w-44 rounded-md border object-cover group-hover:opacity-90 ${photo.kind === "Suspect" ? "border-amber-500" : ""}`} />
    <p className="mt-1 text-xs font-medium">{kinds[photo.kind]} · {formatUtcBR(photo.capturedAtUtc).slice(-8)}</p>
    {photo.kind === "Suspect" && photo.note && <p className="text-xs text-muted-foreground">{photo.note}</p>}
  </button>
);

const StayCard = ({ stay, onOpen }: { stay: StayPhotoSetView; onOpen: (p: StayPhotoView) => void }) => (
  <div className="rounded-lg border p-3">
    <div className="mb-2 flex flex-wrap items-center gap-2 text-sm">
      <span className="font-medium">{stay.dockCode}</span>
      <span>{formatUtcBR(stay.stayStartUtc)}{stay.stayEndUtc ? ` → ${formatUtcBR(stay.stayEndUtc).slice(-8)}` : ""}</span>
      {stay.durationSeconds != null && <span className="text-muted-foreground">({formatDuration(stay.durationSeconds)})</span>}
      {stay.level && <Badge variant="outline">{stay.level}</Badge>}
      {!stay.finalized && <Badge variant="secondary">em andamento</Badge>}
      {stay.suspect && <Badge className="bg-amber-500 text-white hover:bg-amber-500"><AlertTriangle className="mr-1 h-3 w-3" /> Possível troca</Badge>}
    </div>
    {stay.reasons.length > 0 && (
      <ul className="mb-2 list-disc pl-5 text-xs text-muted-foreground">{stay.reasons.map((r) => <li key={r}>{r}</li>)}</ul>
    )}
    <div className="flex gap-3 overflow-x-auto pb-1">{stay.photos.map((p) => <Thumb key={p.id} photo={p} onOpen={onOpen} />)}</div>
  </div>
);

const Photos = () => {
  const photos = usePhotos();
  const actions = usePhotoActions();
  const [editing, setEditing] = useState<DockPhotoView | null>(null);
  const [removing, setRemoving] = useState<DockPhotoView | null>(null);
  const [dock, setDock] = useState(ALL);
  const [suspectOnly, setSuspectOnly] = useState(false);
  const [page, setPage] = useState(1);
  const [open, setOpen] = useState<StayPhotoView | null>(null);
  const [test, setTest] = useState<{ dock: string; url: string } | null>(null);
  const stays = useStayPhotos({ dock: dock === ALL ? undefined : dock, suspectOnly: suspectOnly || undefined, page, pageSize: 10 });
  const data = photos.data;
  const pages = stays.data ? Math.max(1, Math.ceil(stays.data.total / stays.data.pageSize)) : 1;

  useEffect(() => () => { if (test) URL.revokeObjectURL(test.url); }, [test]);

  const runTest = (dockCode: string) => actions.test.mutate(dockCode, { onSuccess: (url) => setTest({ dock: dockCode, url }) });

  return (
    <>
      <PageHeader title="Fotos"
        description="Fotos da câmera durante cada permanência, para conferir se o tempo registrado foi de um só caminhão ou de dois em sequência. Ficam guardadas só neste computador." />

      {photos.isLoading && <Loading />}
      {photos.error && <ErrorAlert error={photos.error} />}
      {data && (
        <Card className="mb-6">
          <CardHeader>
            <CardTitle className="text-base">Docas</CardTitle>
            <CardDescription>
              Com a doca ocupada, o coletor tira uma foto a cada {data.captureIntervalSeconds} s. Quando a permanência termina, guarda a de entrada, a de saída
              e as de antes e depois dos momentos suspeitos de troca (vaga vazia por alguns segundos, muitas quedas seguidas ou 2 veículos na área) e apaga
              as demais. As fotos ficam {data.retentionDays} dias. Guardadas agora: {formatNumber(data.storedPhotos)} foto(s), {formatBytes(data.storedBytes)}.
            </CardDescription>
          </CardHeader>
          <CardContent>
            {data.docks.length === 0 ? (
              <p className="py-4 text-sm text-muted-foreground">Nenhuma doca vinculada. Vincule um cenário a uma doca em Docas.</p>
            ) : (
              <Table>
                <TableHeader>
                  <TableRow><TableHead>Doca</TableHead><TableHead>Situação</TableHead><TableHead>Câmera</TableHead><TableHead>Fotos</TableHead><TableHead /></TableRow>
                </TableHeader>
                <TableBody>
                  {data.docks.map((d) => (
                    <TableRow key={d.dockCode}>
                      <TableCell className="font-medium">{d.dockCode}</TableCell>
                      <TableCell>{d.situation}{d.occupied && <span className="text-muted-foreground"> · com caminhão</span>}</TableCell>
                      <TableCell>{d.options ? d.cameraName ?? `Câmera ${d.options.cameraId}` : <span className="text-muted-foreground">não configurado</span>}</TableCell>
                      <TableCell>
                        <Badge variant={states[d.state].variant}>{states[d.state].label}</Badge>
                        {d.state === "Capturing" && d.currentStayStartUtc && (
                          <p className="mt-1 text-xs text-muted-foreground">desde {formatUtcBR(d.currentStayStartUtc)} · {d.currentPhotos} foto(s)</p>
                        )}
                        {d.lastError && <p className="mt-1 max-w-md text-xs text-destructive">{d.lastError}</p>}
                        {d.nextAttemptUtc && <p className="text-xs text-muted-foreground">nova tentativa às {formatUtcBR(d.nextAttemptUtc)}</p>}
                      </TableCell>
                      <TableCell className="whitespace-nowrap text-right">
                        <Button variant="ghost" size="sm" onClick={() => setEditing(d)} disabled={data.cameras.length === 0} aria-label={`Configurar a doca ${d.dockCode}`}>
                          <Settings2 className="mr-1 h-4 w-4" /> Configurar
                        </Button>
                        {d.options && <>
                          <Button variant="ghost" size="sm" disabled={actions.test.isPending} onClick={() => runTest(d.dockCode)} aria-label={`Testar a doca ${d.dockCode}`}>
                            {actions.test.isPending && actions.test.variables === d.dockCode ? <Loader2 className="mr-1 h-4 w-4 animate-spin" /> : <Camera className="mr-1 h-4 w-4" />} Testar
                          </Button>
                          <Button variant="ghost" size="sm" className="text-destructive" onClick={() => setRemoving(d)} aria-label={`Remover a doca ${d.dockCode}`}>
                            <Trash2 className="h-4 w-4" />
                          </Button>
                        </>}
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            )}
            {data.cameras.length === 0 && <p className="pt-3 text-sm text-muted-foreground">Cadastre a câmera da doca em Câmeras antes de configurar.</p>}
          </CardContent>
        </Card>
      )}

      <Card>
        <CardHeader>
          <CardTitle className="text-base">Permanências com fotos</CardTitle>
          <CardDescription>Compare a foto de entrada com a de saída. Em "Possível troca", as fotos de antes e depois mostram se outro caminhão encostou.</CardDescription>
        </CardHeader>
        <CardContent className="space-y-4">
          <div className="flex flex-wrap items-end gap-4">
            <div className="space-y-1.5">
              <Label htmlFor="filter-dock">Doca</Label>
              <Select value={dock} onValueChange={(v) => { setDock(v); setPage(1); }}>
                <SelectTrigger id="filter-dock" className="w-40"><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem value={ALL}>Todas</SelectItem>
                  {(data?.docks ?? []).map((d) => <SelectItem key={d.dockCode} value={d.dockCode}>{d.dockCode}</SelectItem>)}
                </SelectContent>
              </Select>
            </div>
            <div className="flex items-center gap-2 pb-2">
              <Checkbox id="filter-suspect" checked={suspectOnly} onCheckedChange={(v) => { setSuspectOnly(v === true); setPage(1); }} />
              <Label htmlFor="filter-suspect">Só possível troca de caminhão</Label>
            </div>
          </div>
          {stays.isLoading && <Loading />}
          {stays.error && <ErrorAlert error={stays.error} />}
          {stays.data && (stays.data.items.length === 0 ? (
            <p className="py-4 text-sm text-muted-foreground">Nenhuma permanência com fotos{suspectOnly ? " com possível troca" : ""}.</p>
          ) : (
            <>
              {stays.data.items.map((s) => <StayCard key={s.id} stay={s} onOpen={setOpen} />)}
              <div className="flex items-center justify-between text-sm">
                <span className="text-muted-foreground">{formatNumber(stays.data.total)} permanência(s) · página {page} de {pages}</span>
                <div className="flex gap-2">
                  <Button variant="outline" size="sm" disabled={page <= 1} onClick={() => setPage(page - 1)}>Anterior</Button>
                  <Button variant="outline" size="sm" disabled={page >= pages} onClick={() => setPage(page + 1)}>Próxima</Button>
                </div>
              </div>
            </>
          ))}
        </CardContent>
      </Card>

      <Dialog open={editing !== null} onOpenChange={(o) => { if (!o) setEditing(null); }}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Fotos da doca {editing?.dockCode}</DialogTitle>
            <DialogDescription>Câmera que tira as fotos enquanto houver caminhão. Use Testar para conferir o enquadramento.</DialogDescription>
          </DialogHeader>
          {editing && data && <PhotoForm dock={editing} overview={data} onClose={() => setEditing(null)} />}
        </DialogContent>
      </Dialog>

      <Dialog open={removing !== null} onOpenChange={(o) => { if (!o) setRemoving(null); }}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Remover as fotos da doca {removing?.dockCode}?</DialogTitle>
            <DialogDescription>O coletor para de tirar fotos dessa doca. As fotos já guardadas ficam até o prazo.</DialogDescription>
          </DialogHeader>
          <DialogFooter>
            <Button variant="outline" onClick={() => setRemoving(null)}>Cancelar</Button>
            <Button variant="destructive" disabled={actions.remove.isPending}
              onClick={() => removing && actions.remove.mutate(removing.dockCode, { onSuccess: () => setRemoving(null) })}>Remover</Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <Dialog open={open !== null} onOpenChange={(o) => { if (!o) setOpen(null); }}>
        <DialogContent className="max-w-4xl">
          <DialogHeader>
            <DialogTitle>{open ? `${kinds[open.kind]} · ${formatUtcBR(open.capturedAtUtc)}` : ""}</DialogTitle>
            {open?.note && <DialogDescription>{open.note}</DialogDescription>}
          </DialogHeader>
          {open && <img src={collectorApi.photoUrl(open.id)} alt={open.note ?? kinds[open.kind]} className="w-full rounded-md" />}
        </DialogContent>
      </Dialog>

      <Dialog open={test !== null} onOpenChange={(o) => { if (!o) setTest(null); }}>
        <DialogContent className="max-w-4xl">
          <DialogHeader>
            <DialogTitle>Foto de teste da doca {test?.dock}</DialogTitle>
            <DialogDescription>Tirada agora e não guardada. Confira se a vaga aparece inteira.</DialogDescription>
          </DialogHeader>
          {test && <img src={test.url} alt={`Foto de teste da doca ${test.dock}`} className="w-full rounded-md" />}
        </DialogContent>
      </Dialog>
    </>
  );
};

export default Photos;
