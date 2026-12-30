import { useEffect, useRef, useState } from "react";
import type { PointerEvent as ReactPointerEvent } from "react";
import { Controller, useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { AlertTriangle, Camera, Clock, Link2, Loader2, Scissors, Settings2, Trash2, Undo2 } from "lucide-react";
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
import { usePhotoActions, usePhotos, useStayPhotos } from "@/hooks/usePhotos";
import { collectorApi } from "@/lib/collectorApi";
import { formatBytes, formatDuration, formatNumber, formatUtcBR } from "@/lib/dateBR";
import type {
  DockPhotoView, PhotoAiVerdict, PhotoAiView, PhotoOverview, PhotoRegion, StayDecisionAction, StayPhotoFilter, StayPhotoKind, StayPhotoSetView, StaySwapAction, StaySwapView,
} from "@/lib/types";

const states: Record<DockPhotoView["state"], { label: string; variant: "default" | "destructive" | "outline" | "secondary" }> = {
  Disabled: { label: "desligado", variant: "outline" },
  Idle: { label: "aguardando caminhão", variant: "secondary" },
  Capturing: { label: "tirando fotos", variant: "default" },
  Failed: { label: "com falha", variant: "destructive" },
};

const kinds: Record<StayPhotoKind, string> = { Pending: "Em andamento", Entry: "Entrada", Parked: "Parado", Exit: "Última na vaga", Arriving: "Entrando", LastSeen: "Antes de sair", Leaving: "Saindo", Suspect: "Possível troca" };

const filters: { value: StayPhotoFilter; label: string }[] = [
  { value: "marked", label: "Com marcação ou decisão" },
  { value: "same", label: "Provável mesmo caminhão" },
  { value: "already", label: "Caminhão já estava na doca" },
  { value: "suspect", label: "Possível troca" },
  { value: "decided", label: "Com decisão" },
  { value: "all", label: "Todas as permanências" },
];

const ALL = "__all__";
const clock = (iso: string | null) => (iso ? formatUtcBR(iso).slice(-8) : "");
const score = (n: number | null) => (n == null ? "" : n.toLocaleString("pt-BR", { minimumFractionDigits: 2, maximumFractionDigits: 2 }));

const schema = z.object({
  cameraId: z.string().min(1, "Escolha a câmera."),
  enabled: z.boolean(),
  liveCheck: z.boolean(),
  aiCheck: z.boolean(),
  cloudUpload: z.boolean(),
  autoJoin: z.boolean(),
  autoJoinThreshold: z.coerce.number().min(0.5, "De 0,50 a 0,99.").max(0.99, "De 0,50 a 0,99."),
});
type Form = z.infer<typeof schema>;

const FieldError = ({ message }: { message?: string }) => (message ? <p className="text-xs text-destructive">{message}</p> : null);

/** Desenha a região da vaga arrastando sobre a foto; mostra a região atual (ou a padrão, tracejada). */
const RegionEditor = ({ photo, region, fallback, onChange }: {
  photo: string | null; region: PhotoRegion | null; fallback: PhotoRegion; onChange: (r: PhotoRegion | null) => void;
}) => {
  const box = useRef<HTMLDivElement>(null);
  const [start, setStart] = useState<{ x: number; y: number } | null>(null);
  const point = (e: ReactPointerEvent) => {
    const rect = box.current!.getBoundingClientRect();
    return { x: Math.min(1, Math.max(0, (e.clientX - rect.left) / rect.width)), y: Math.min(1, Math.max(0, (e.clientY - rect.top) / rect.height)) };
  };
  const shown = region ?? fallback;
  return (
    <div className="space-y-1.5">
      <div ref={box} className="relative aspect-video w-full cursor-crosshair select-none overflow-hidden rounded-md border bg-muted touch-none"
        data-testid="region-editor"
        onPointerDown={(e) => { if (!photo) return; e.currentTarget.setPointerCapture?.(e.pointerId); setStart(point(e)); }}
        onPointerMove={(e) => {
          if (!start) return;
          const p = point(e);
          onChange({ x: Math.min(start.x, p.x), y: Math.min(start.y, p.y), width: Math.abs(p.x - start.x), height: Math.abs(p.y - start.y) });
        }}
        onPointerUp={() => setStart(null)}>
        {photo ? <img src={photo} alt="Foto para desenhar a região da vaga" className="pointer-events-none h-full w-full object-cover" draggable={false} />
          : <p className="flex h-full items-center justify-center p-4 text-center text-sm text-muted-foreground">Tire uma foto de teste para desenhar a região da vaga.</p>}
        <div className={`pointer-events-none absolute border-2 ${region ? "border-amber-400 bg-amber-400/15" : "border-dashed border-sky-400"}`}
          style={{ left: `${shown.x * 100}%`, top: `${shown.y * 100}%`, width: `${shown.width * 100}%`, height: `${shown.height * 100}%` }} />
      </div>
      <p className="text-xs text-muted-foreground">
        {region ? "Região desenhada (amarelo)." : "Sem região desenhada: vale a padrão (tracejada)."} Arraste sobre a foto para marcar só a vaga, como a faixa amarela.
      </p>
    </div>
  );
};

const PhotoForm = ({ dock, overview, onClose }: { dock: DockPhotoView; overview: PhotoOverview; onClose: () => void }) => {
  const actions = usePhotoActions();
  const [region, setRegion] = useState<PhotoRegion | null>(dock.options?.region ?? null);
  const [photo, setPhoto] = useState<string | null>(null);
  const form = useForm<Form>({
    resolver: zodResolver(schema),
    defaultValues: {
      cameraId: String(dock.options?.cameraId ?? overview.cameras[0]?.cameraId ?? ""),
      enabled: dock.options?.enabled ?? true,
      liveCheck: dock.options?.liveCheck ?? true,
      aiCheck: dock.options?.aiCheck ?? false,
      cloudUpload: dock.options?.cloudUpload ?? false,
      autoJoin: dock.options?.autoJoin ?? false,
      autoJoinThreshold: dock.options?.autoJoinThreshold ?? 0.85,
    },
  });
  useEffect(() => () => { if (photo) URL.revokeObjectURL(photo); }, [photo]);
  const errors = form.formState.errors;
  const autoJoin = form.watch("autoJoin");
  const submit = form.handleSubmit((v) => actions.save.mutate({
    dockCode: dock.dockCode, cameraId: Number(v.cameraId), enabled: v.enabled, region: region && region.width > 0.02 && region.height > 0.02 ? region : null,
    autoJoin: v.autoJoin, autoJoinThreshold: v.autoJoinThreshold, liveCheck: v.liveCheck, aiCheck: v.aiCheck, cloudUpload: v.cloudUpload,
  }, { onSuccess: onClose }));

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
      </div>
      <div className="flex items-center gap-2">
        <Controller control={form.control} name="enabled" render={({ field }) => (
          <Checkbox id="photo-enabled" checked={field.value} onCheckedChange={(v) => field.onChange(v === true)} />
        )} />
        <Label htmlFor="photo-enabled">Tirar fotos enquanto houver caminhão na doca</Label>
      </div>

      <div className="space-y-2 rounded-md border p-3">
        <div className="flex items-center justify-between gap-2">
          <p className="text-sm font-medium">Região da vaga</p>
          <div className="flex gap-2">
            <Button type="button" variant="outline" size="sm" disabled={!dock.options || actions.test.isPending}
              onClick={() => actions.test.mutate(dock.dockCode, { onSuccess: (url) => setPhoto(url) })}>
              {actions.test.isPending ? <Loader2 className="mr-1 h-4 w-4 animate-spin" /> : <Camera className="mr-1 h-4 w-4" />} Tirar foto
            </Button>
            <Button type="button" variant="ghost" size="sm" disabled={!region} onClick={() => setRegion(null)}>Usar a padrão</Button>
          </div>
        </div>
        <RegionEditor photo={photo} region={region} fallback={overview.defaultRegion} onChange={setRegion} />
        {!dock.options && <p className="text-xs text-muted-foreground">Salve a câmera primeiro para tirar a foto e desenhar a região.</p>}
      </div>

      <div className="space-y-2 rounded-md border p-3">
        <div className="flex items-center gap-2">
          <Controller control={form.control} name="liveCheck" render={({ field }) => (
            <Checkbox id="photo-livecheck" checked={field.value} onCheckedChange={(v) => field.onChange(v === true)} />
          )} />
          <Label htmlFor="photo-livecheck">Conferir por foto antes de liberar a doca</Label>
        </div>
        <p className="text-xs text-muted-foreground">
          Quando a câmera deixa de detectar o caminhão, o coletor tira fotos e, enquanto for o mesmo caminhão, mantém a doca ocupada e o tempo correndo.
        </p>
      </div>

      <div className="space-y-2 rounded-md border p-3">
        <div className="flex items-center gap-2">
          <Controller control={form.control} name="aiCheck" render={({ field }) => (
            <Checkbox id="photo-aicheck" checked={field.value} disabled={!overview.ai.hasKey} onCheckedChange={(v) => field.onChange(v === true)} />
          )} />
          <Label htmlFor="photo-aicheck">Consultar o Claude quando a comparação ficar em dúvida</Label>
        </div>
        <p className="text-xs text-muted-foreground">
          Se a resposta for segura, também separa sozinho dois caminhões de cor parecida. Envia para a Anthropic, pela internet, só o recorte da vaga das duas fotos, que pode mostrar placas e pessoas. Cada consulta tem custo.
          {!overview.ai.hasKey && " Cadastre antes a chave da API, no quadro Claude."}
        </p>
      </div>

      <div className="space-y-2 rounded-md border p-3">
        <div className="flex items-center gap-2">
          <Controller control={form.control} name="cloudUpload" render={({ field }) => (
            <Checkbox id="photo-cloud" checked={field.value} onCheckedChange={(v) => field.onChange(v === true)} />
          )} />
          <Label htmlFor="photo-cloud">Enviar as fotos de entrada e saída para o painel</Label>
        </div>
        <p className="text-xs text-muted-foreground">
          Guarda no Supabase até 4 fotos por caminhão (entrada, parado, última na vaga e saindo), que podem mostrar placas e pessoas. No painel, só quem
          entra com login e tem acesso ao site as vê. Ao ligar, as fotos já guardadas neste computador também são enviadas.
        </p>
      </div>

      <div className="space-y-2 rounded-md border p-3">
        <div className="flex items-center gap-2">
          <Controller control={form.control} name="autoJoin" render={({ field }) => (
            <Checkbox id="photo-autojoin" checked={field.value} onCheckedChange={(v) => field.onChange(v === true)} />
          )} />
          <Label htmlFor="photo-autojoin">Juntar os tempos automaticamente quando for o mesmo caminhão</Label>
        </div>
        <div className="flex items-center gap-2 pl-6">
          <Label htmlFor="photo-autojoin-threshold" className="text-sm font-normal">a partir da nota</Label>
          <Input id="photo-autojoin-threshold" type="number" step="0.01" min={0.5} max={0.99} className="w-24" disabled={!autoJoin}
            {...form.register("autoJoinThreshold")} />
        </div>
        <FieldError message={errors.autoJoinThreshold?.message} />
        <p className="text-xs text-muted-foreground">
          Desligado, nada é juntado sem a sua decisão. A marcação de "provável mesmo caminhão" aparece a partir da nota {score(overview.similarityThreshold)}.
          Recomendação: decidir à mão por algumas semanas antes de ligar.
        </p>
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

const Thumb = ({ photoId, label, note, highlight, onOpen }: {
  photoId: number; label: string; note?: string | null; highlight?: boolean; onOpen: (p: { id: number; label: string; note?: string | null }) => void;
}) => (
  <button type="button" onClick={() => onOpen({ id: photoId, label, note })} className="group w-44 shrink-0 text-left" aria-label={`Abrir foto: ${note ?? label}`}>
    <img src={collectorApi.photoUrl(photoId)} alt={note ?? label} loading="lazy"
      className={`aspect-video w-44 rounded-md border object-cover group-hover:opacity-90 ${highlight ? "border-2 border-amber-500" : ""}`} />
    <p className="mt-1 text-xs font-medium">{label}</p>
    {note && <p className="text-xs text-muted-foreground">{note}</p>}
  </button>
);

const aiVerdicts: Record<PhotoAiVerdict, string> = {
  SameTruck: "mesmo caminhão da permanência anterior",
  DifferentTruck: "caminhão diferente do anterior",
  EmptyBay: "vaga vazia na foto de entrada",
  TruckInBay: "caminhão na vaga",
  Uncertain: "não deu para saber",
};

/** Chave da API e situação da consulta ao Claude. A chave gravada nunca volta para a tela. */
const AiCard = ({ ai }: { ai: PhotoAiView }) => {
  const actions = usePhotoActions();
  const [key, setKey] = useState("");
  const [removing, setRemoving] = useState(false);
  return (
    <Card className="mb-6">
      <CardHeader>
        <CardTitle className="text-base">Claude</CardTitle>
        <CardDescription>
          Segunda opinião nas fotos em que a comparação do coletor fica em dúvida. Envia para a Anthropic só o recorte da vaga, e apenas das docas em que a
          consulta estiver ligada. Sem internet ou sem resposta, vale a regra de sempre. Modelo: {ai.model}.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-3">
        <form className="flex flex-wrap items-end gap-3" onSubmit={(e) => { e.preventDefault(); actions.saveAiKey.mutate(key.trim(), { onSuccess: () => setKey("") }); }}>
          <div className="space-y-1.5">
            <Label htmlFor="ai-key">Chave da API</Label>
            <Input id="ai-key" type="password" autoComplete="off" className="w-80" value={key} onChange={(e) => setKey(e.target.value)}
              placeholder={ai.hasKey ? "•••••• gravada: preencha só para trocar" : "criada no Console da Anthropic"} />
          </div>
          <Button type="submit" disabled={!key.trim() || actions.saveAiKey.isPending}>
            {actions.saveAiKey.isPending && <Loader2 className="mr-2 h-4 w-4 animate-spin" />} Conferir e gravar
          </Button>
          {ai.hasKey && <Button type="button" variant="ghost" className="text-destructive" onClick={() => setRemoving(true)}>Remover a chave</Button>}
        </form>
        {ai.hasKey && (
          <p className="text-sm text-muted-foreground">
            Consultas hoje: {formatNumber(ai.callsToday)} de {formatNumber(ai.maxCallsPerDay)}
            {ai.lastAnswerUtc ? ` · última resposta às ${clock(ai.lastAnswerUtc)}` : ""}
          </p>
        )}
        {ai.lastError && <p className="text-sm text-destructive">{ai.lastError}</p>}
      </CardContent>
      <Dialog open={removing} onOpenChange={setRemoving}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Remover a chave do Claude?</DialogTitle>
            <DialogDescription>A consulta é desligada em todas as docas. Para ligar de novo, será preciso cadastrar a chave outra vez.</DialogDescription>
          </DialogHeader>
          <DialogFooter>
            <Button variant="outline" onClick={() => setRemoving(false)}>Cancelar</Button>
            <Button variant="destructive" disabled={actions.removeAiKey.isPending}
              onClick={() => actions.removeAiKey.mutate(undefined, { onSuccess: () => setRemoving(false) })}>Remover</Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </Card>
  );
};

const decisionText = (s: StayPhotoSetView): string | null => {
  switch (s.decision) {
    case "Joined": return s.decisionAutomatic ? "Tempos juntados automaticamente com a permanência anterior" : "Tempos juntados com a permanência anterior";
    case "KeptSeparate": return "Mantida separada da anterior";
    case "StartAdjusted": return `Entrada ajustada para ${clock(s.alreadySinceUtc)}`;
    case "KeptStart": return "Entrada mantida como registrada";
    default: return null;
  }
};

const swapAiVerdicts: Record<PhotoAiVerdict, string> = {
  SameTruck: "mesmo caminhão",
  DifferentTruck: "caminhões diferentes",
  EmptyBay: "sem caminhão na vaga",
  TruckInBay: "caminhão na vaga antes do vazio",
  Uncertain: "não deu para saber",
};

const seconds = (from: string, to: string) => (new Date(to).getTime() - new Date(from).getTime()) / 1000;

/** Vazio dentro da permanência: fotos de antes e depois, e a decisão de separar em dois caminhões. */
const SwapBox = ({ swap, stay, busy, onDecide, onOpen }: {
  swap: StaySwapView; stay: StayPhotoSetView; busy: boolean; onDecide: (a: StaySwapAction) => void;
  onOpen: (p: { id: number; label: string; note?: string | null }) => void;
}) => {
  const others = stay.swaps.filter((s) => s.id !== swap.id && s.state === "Split");
  const start = others.filter((s) => s.toUtc <= swap.fromUtc).map((s) => s.toUtc).sort().pop() ?? stay.stayStartUtc;
  const end = others.filter((s) => s.fromUtc >= swap.toUtc).map((s) => s.fromUtc).sort()[0] ?? stay.stayEndUtc;
  const taken = (id: number) => { const p = stay.photos.find((x) => x.id === id); return p ? ` · ${clock(p.capturedAtUtc)}` : ""; };
  return (
    <div data-testid={`swap-${swap.id}`} className="mb-3 rounded-md bg-amber-50 p-2 dark:bg-amber-950/30">
      <p className="mb-2 text-xs font-medium">
        Vaga vazia por {formatNumber(Math.round(swap.gapSeconds))} s, de {clock(swap.fromUtc)} a {clock(swap.toUtc)}
        {swap.colorScore != null ? ` · semelhança de cor ${score(swap.colorScore)}` : ""}
      </p>
      <div className="flex gap-3 overflow-x-auto">
        {swap.beforePhotoId != null && <Thumb photoId={swap.beforePhotoId} label={`Antes${taken(swap.beforePhotoId)}`} onOpen={onOpen} />}
        {swap.afterPhotoId != null && <Thumb photoId={swap.afterPhotoId} label={`Depois${taken(swap.afterPhotoId)}`} onOpen={onOpen} />}
      </div>
      {swap.aiVerdict && <p className="mt-2 text-xs text-muted-foreground">Claude: {swapAiVerdicts[swap.aiVerdict]}.{swap.aiReason ? ` ${swap.aiReason}` : ""}</p>}
      <div className="mt-2 flex flex-wrap items-center gap-2">
        {swap.state === "Open" ? (
          <>
            <Button size="sm" disabled={busy} onClick={() => onDecide("Split")}><Scissors className="mr-1 h-4 w-4" /> Separar</Button>
            <Button size="sm" variant="outline" disabled={busy} onClick={() => onDecide("Keep")}>É o mesmo caminhão</Button>
          </>
        ) : (
          <>
            <span className="text-sm">
              {swap.state === "Kept" ? "Mesmo caminhão: permanência mantida inteira"
                : `${swap.automatic ? "Separados automaticamente" : "Separados"}: ${clock(start)} a ${clock(swap.fromUtc)} (${formatDuration(seconds(start, swap.fromUtc))})${end ? ` e ${clock(swap.toUtc)} a ${clock(end)} (${formatDuration(seconds(swap.toUtc, end))})` : ""}`}
            </span>
            <Button variant="ghost" size="sm" disabled={busy} onClick={() => onDecide("Undo")} aria-label="Desfazer a decisão da troca"><Undo2 className="mr-1 h-4 w-4" /> Desfazer</Button>
          </>
        )}
        {swap.pending && <Badge variant="secondary">aguardando envio ao Supabase</Badge>}
      </div>
      {swap.pending && swap.error && <p className="mt-1 text-xs text-destructive">{swap.error}</p>}
    </div>
  );
};

const StayCard = ({ stay, busy, onDecide, onSwap, onOpen }: {
  stay: StayPhotoSetView; busy: boolean; onDecide: (a: StayDecisionAction) => void; onSwap: (swapId: number, a: StaySwapAction) => void; onOpen: (p: { id: number; label: string; note?: string | null }) => void;
}) => {
  const entry = stay.photos.find((p) => p.kind === "Entry") ?? stay.photos[0];
  const decided = decisionText(stay);
  const split = stay.swaps.some((s) => s.state === "Split");
  const open = stay.suspect && (stay.swaps.length === 0 || stay.swaps.some((s) => s.state === "Open"));
  return (
    <div className="rounded-lg border p-3">
      <div className="mb-2 flex flex-wrap items-center gap-2 text-sm">
        <span className="font-medium">{stay.dockCode}</span>
        <span>{formatUtcBR(stay.stayStartUtc)}{stay.stayEndUtc ? ` → ${clock(stay.stayEndUtc)}` : ""}</span>
        {stay.durationSeconds != null && <span className="text-muted-foreground">({formatDuration(stay.durationSeconds)})</span>}
        {stay.level && <Badge variant="outline">{stay.level}</Badge>}
        {!stay.finalized && <Badge variant="secondary">em andamento</Badge>}
        {stay.finalized && !stay.level && <Badge variant="outline">presença curta</Badge>}
        {stay.sameTruckScore != null && <Badge className="bg-sky-600 text-white hover:bg-sky-600"><Link2 className="mr-1 h-3 w-3" /> Provável mesmo caminhão · {score(stay.sameTruckScore)}</Badge>}
        {stay.alreadySinceUtc && <Badge className="bg-violet-600 text-white hover:bg-violet-600"><Clock className="mr-1 h-3 w-3" /> Já estava na doca às {clock(stay.alreadySinceUtc)}</Badge>}
        {split && <Badge className="bg-emerald-600 text-white hover:bg-emerald-600"><Scissors className="mr-1 h-3 w-3" /> {stay.swaps.filter((s) => s.state === "Split").length + 1} caminhões</Badge>}
        {open && <Badge className="bg-amber-500 text-white hover:bg-amber-500"><AlertTriangle className="mr-1 h-3 w-3" /> Possível troca</Badge>}
      </div>
      {stay.reasons.length > 0 && <ul className="mb-2 list-disc pl-5 text-xs text-muted-foreground">{stay.reasons.map((r) => <li key={r}>{r}</li>)}</ul>}

      {stay.aiVerdict && <p className="mb-2 text-xs text-muted-foreground">Claude: {aiVerdicts[stay.aiVerdict]}.{stay.aiReason ? ` ${stay.aiReason}` : ""}</p>}

      {stay.sameTruckPhotoId != null && entry && (
        <div className="mb-3 rounded-md bg-sky-50 p-2 dark:bg-sky-950/30">
          <p className="mb-2 text-xs font-medium">Compare: última foto da permanência anterior (saída às {clock(stay.previousEndUtc)}) × entrada desta</p>
          <div className="flex gap-3 overflow-x-auto">
            <Thumb photoId={stay.sameTruckPhotoId} label="Anterior · última foto" onOpen={onOpen} />
            <Thumb photoId={entry.id} label={`Esta · entrada ${clock(entry.capturedAtUtc)}`} onOpen={onOpen} />
          </div>
        </div>
      )}
      {stay.alreadyPhotoId != null && entry && (
        <div className="mb-3 rounded-md bg-violet-50 p-2 dark:bg-violet-950/30">
          <p className="mb-2 text-xs font-medium">Compare: presença curta às {clock(stay.alreadySinceUtc)} × entrada registrada</p>
          <div className="flex gap-3 overflow-x-auto">
            <Thumb photoId={stay.alreadyPhotoId} label={`Presença curta · ${clock(stay.alreadySinceUtc)}`} onOpen={onOpen} />
            <Thumb photoId={entry.id} label={`Entrada registrada · ${clock(stay.stayStartUtc)}`} onOpen={onOpen} />
          </div>
        </div>
      )}

      {stay.swaps.map((s) => <SwapBox key={s.id} swap={s} stay={stay} busy={busy} onDecide={(a) => onSwap(s.id, a)} onOpen={onOpen} />)}

      <div className="flex gap-3 overflow-x-auto pb-1">
        {stay.photos.map((p) => <Thumb key={p.id} photoId={p.id} label={`${kinds[p.kind]} · ${clock(p.capturedAtUtc)}`}
          note={p.kind === "Suspect" ? p.note : null} highlight={p.kind === "Suspect"} onOpen={onOpen} />)}
      </div>

      {stay.finalized && (
        <div className="mt-3 flex flex-wrap items-center gap-2 border-t pt-3">
          {decided ? (
            <>
              <span className="text-sm">{decided}</span>
              {stay.decisionPending && <Badge variant="secondary" title={stay.decisionError ?? undefined}>aguardando envio ao Supabase</Badge>}
              <Button variant="ghost" size="sm" disabled={busy} onClick={() => onDecide("Undo")}><Undo2 className="mr-1 h-4 w-4" /> Desfazer</Button>
            </>
          ) : (
            <>
              {stay.sameTruckScore != null && <>
                <Button size="sm" disabled={busy} onClick={() => onDecide("Join")}>Juntar os tempos</Button>
                <Button size="sm" variant="outline" disabled={busy} onClick={() => onDecide("KeepSeparate")}>Manter separadas</Button>
              </>}
              {stay.alreadySinceUtc && <>
                <Button size="sm" disabled={busy} onClick={() => onDecide("AdjustStart")}>Ajustar a entrada para {clock(stay.alreadySinceUtc)}</Button>
                <Button size="sm" variant="outline" disabled={busy} onClick={() => onDecide("KeepStart")}>Manter a entrada</Button>
              </>}
              {stay.sameTruckScore == null && stay.canJoin && (
                <Button size="sm" variant="ghost" disabled={busy} onClick={() => onDecide("Join")}><Link2 className="mr-1 h-4 w-4" /> Juntar com a anterior</Button>
              )}
            </>
          )}
          {stay.decisionError && stay.decisionPending && <p className="w-full text-xs text-destructive">{stay.decisionError}</p>}
        </div>
      )}
    </div>
  );
};

const Photos = () => {
  const photos = usePhotos();
  const actions = usePhotoActions();
  const [editing, setEditing] = useState<DockPhotoView | null>(null);
  const [removing, setRemoving] = useState<DockPhotoView | null>(null);
  const [dock, setDock] = useState(ALL);
  const [filter, setFilter] = useState<StayPhotoFilter>("marked");
  const [page, setPage] = useState(1);
  const [open, setOpen] = useState<{ id: number; label: string; note?: string | null } | null>(null);
  const [confirmJoin, setConfirmJoin] = useState<StayPhotoSetView | null>(null);
  const [test, setTest] = useState<{ dock: string; url: string } | null>(null);
  const stays = useStayPhotos({ dock: dock === ALL ? undefined : dock, filter, page, pageSize: 10 });
  const data = photos.data;
  const pages = stays.data ? Math.max(1, Math.ceil(stays.data.total / stays.data.pageSize)) : 1;

  useEffect(() => () => { if (test) URL.revokeObjectURL(test.url); }, [test]);

  const runTest = (dockCode: string) => actions.test.mutate(dockCode, { onSuccess: (url) => setTest({ dock: dockCode, url }) });
  const decide = (stay: StayPhotoSetView, action: StayDecisionAction) => {
    // "Juntar com a anterior" sem marcação pede confirmação: a comparação não indicou o mesmo caminhão.
    if (action === "Join" && stay.sameTruckScore == null) { setConfirmJoin(stay); return; }
    actions.decide.mutate({ setId: stay.id, action });
  };

  return (
    <>
      <PageHeader title="Fotos"
        description="Fotos da câmera durante cada permanência. A comparação das fotos marca quando duas permanências parecem ser o mesmo caminhão ou quando o caminhão já estava na doca antes; você decide se os tempos devem ser juntados. As fotos ficam neste computador; só saem dele com a consulta ao Claude ou o envio ao painel ligados." />

      {photos.isLoading && <Loading />}
      {photos.error && <ErrorAlert error={photos.error} />}
      {data && (
        <Card className="mb-6">
          <CardHeader>
            <CardTitle className="text-base">Docas</CardTitle>
            <CardDescription>
              Com a doca ocupada, o coletor tira uma foto a cada {data.captureIntervalSeconds} s. Quando a permanência termina, guarda a de entrada, a de
              saída e as de antes e depois dos momentos suspeitos de troca, e compara a entrada com a permanência anterior e com presenças curtas
              anteriores. As fotos ficam {data.retentionDays} dias. Guardadas agora: {formatNumber(data.storedPhotos)} foto(s), {formatBytes(data.storedBytes)}.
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
                      <TableCell>
                        {d.options ? d.cameraName ?? `Câmera ${d.options.cameraId}` : <span className="text-muted-foreground">não configurado</span>}
                        {d.options && <p className="text-xs text-muted-foreground">
                          {d.options.region ? "região desenhada" : "região padrão"} · {d.options.autoJoin ? `junção automática a partir de ${score(d.options.autoJoinThreshold)}` : "junção manual"} · {d.options.liveCheck ? "conferência ao vivo" : "sem conferência ao vivo"}{d.options.aiCheck ? " · Claude nas dúvidas" : ""}{d.options.cloudUpload ? " · fotos no painel" : ""}
                        </p>}
                      </TableCell>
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
            {(data.upload.pending > 0 || data.upload.lastError) && (
              <p className={`pt-3 text-sm ${data.upload.lastError ? "text-destructive" : "text-muted-foreground"}`}>
                Fotos para o painel: {formatNumber(data.upload.pending)} permanência(s) aguardando envio.{data.upload.lastError ? ` ${data.upload.lastError}` : ""}
              </p>
            )}
            {data.cameras.length === 0 && <p className="pt-3 text-sm text-muted-foreground">Cadastre a câmera da doca em Câmeras antes de configurar.</p>}
          </CardContent>
        </Card>
      )}

      {data && <AiCard ai={data.ai} />}

      <Card>
        <CardHeader>
          <CardTitle className="text-base">Permanências para conferir</CardTitle>
          <CardDescription>
            Compare as fotos lado a lado e decida. Quando a vaga fica vazia por alguns segundos e a cor do caminhão muda, os tempos são separados
            sozinhos; na dúvida, use "Separar". "Separar", "Juntar os tempos" e "Ajustar a entrada" mudam o painel, os relatórios e os indicadores;
            os dados do coletor e o tempo real (sinalizador e overlay) não mudam. Toda decisão pode ser desfeita.
          </CardDescription>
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
            <div className="space-y-1.5">
              <Label htmlFor="filter-kind">Mostrar</Label>
              <Select value={filter} onValueChange={(v) => { setFilter(v as StayPhotoFilter); setPage(1); }}>
                <SelectTrigger id="filter-kind" className="w-64"><SelectValue /></SelectTrigger>
                <SelectContent>{filters.map((f) => <SelectItem key={f.value} value={f.value}>{f.label}</SelectItem>)}</SelectContent>
              </Select>
            </div>
          </div>
          {stays.isLoading && <Loading />}
          {stays.error && <ErrorAlert error={stays.error} />}
          {stays.data && (stays.data.items.length === 0 ? (
            <p className="py-4 text-sm text-muted-foreground">Nenhuma permanência para mostrar com este filtro.</p>
          ) : (
            <>
              {stays.data.items.map((s) => (
                <StayCard key={s.id} stay={s} busy={actions.decide.isPending || actions.decideSwap.isPending} onDecide={(a) => decide(s, a)}
                  onSwap={(swapId, action) => actions.decideSwap.mutate({ setId: s.id, swapId, action })} onOpen={setOpen} />
              ))}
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
        <DialogContent className="max-w-2xl">
          <DialogHeader>
            <DialogTitle>Fotos da doca {editing?.dockCode}</DialogTitle>
            <DialogDescription>Câmera, região da vaga usada na comparação e junção automática.</DialogDescription>
          </DialogHeader>
          {editing && data && <PhotoForm dock={editing} overview={data} onClose={() => setEditing(null)} />}
        </DialogContent>
      </Dialog>

      <Dialog open={removing !== null} onOpenChange={(o) => { if (!o) setRemoving(null); }}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Remover as fotos da doca {removing?.dockCode}?</DialogTitle>
            <DialogDescription>O coletor para de tirar fotos dessa doca. As fotos e as decisões já tomadas ficam.</DialogDescription>
          </DialogHeader>
          <DialogFooter>
            <Button variant="outline" onClick={() => setRemoving(null)}>Cancelar</Button>
            <Button variant="destructive" disabled={actions.remove.isPending}
              onClick={() => removing && actions.remove.mutate(removing.dockCode, { onSuccess: () => setRemoving(null) })}>Remover</Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <Dialog open={confirmJoin !== null} onOpenChange={(o) => { if (!o) setConfirmJoin(null); }}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Juntar com a permanência anterior?</DialogTitle>
            <DialogDescription>
              A comparação das fotos não indicou o mesmo caminhão. Junte só se as fotos mostrarem que o caminhão continuou na doca. A decisão pode ser desfeita.
            </DialogDescription>
          </DialogHeader>
          <DialogFooter>
            <Button variant="outline" onClick={() => setConfirmJoin(null)}>Cancelar</Button>
            <Button disabled={actions.decide.isPending}
              onClick={() => confirmJoin && actions.decide.mutate({ setId: confirmJoin.id, action: "Join" }, { onSuccess: () => setConfirmJoin(null) })}>Juntar</Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <Dialog open={open !== null} onOpenChange={(o) => { if (!o) setOpen(null); }}>
        <DialogContent className="max-w-4xl">
          <DialogHeader>
            <DialogTitle>{open?.label}</DialogTitle>
            {open?.note && <DialogDescription>{open.note}</DialogDescription>}
          </DialogHeader>
          {open && <img src={collectorApi.photoUrl(open.id)} alt={open.note ?? open.label} className="w-full rounded-md" />}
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
