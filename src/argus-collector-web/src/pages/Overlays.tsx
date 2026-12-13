import { useRef, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { Loader2, PlugZap, RefreshCw, RotateCcw, Settings2 } from "lucide-react";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Checkbox } from "@/components/ui/checkbox";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { Textarea } from "@/components/ui/textarea";
import { ErrorAlert, Loading, PageHeader, Stat } from "@/components/common/Feedback";
import { collectorApi } from "@/lib/collectorApi";
import { formatNumber, formatUtcBR } from "@/lib/dateBR";
import type { CountingDirection, OverlayCamera, OverlayOptions, OverlayOverview, OverlayView } from "@/lib/types";

const NONE = "none";
const positions: [string, string][] = [
  ["topLeft", "Superior esquerda"], ["top", "Superior centro"], ["topRight", "Superior direita"],
  ["bottomLeft", "Inferior esquerda"], ["bottom", "Inferior centro"], ["bottomRight", "Inferior direita"],
];
const colors: [string, string][] = [["white", "Branco"], ["black", "Preto"], ["red", "Vermelho"], ["semiTransparent", "Semitransparente"], ["transparent", "Transparente"]];
const states: Record<OverlayView["state"], { label: string; variant: "default" | "destructive" | "outline" | "secondary" }> = {
  Disabled: { label: "desligado", variant: "outline" },
  Pending: { label: "aguardando envio", variant: "secondary" },
  Updated: { label: "atualizado", variant: "default" },
  Failed: { label: "com falha", variant: "destructive" },
};

const Options = ({ id, label, value, items, onChange }: { id: string; label: string; value: string; items: [string, string][]; onChange: (v: string) => void }) => (
  <div className="space-y-1.5">
    <Label htmlFor={id}>{label}</Label>
    <Select value={value} onValueChange={onChange}>
      <SelectTrigger id={id}><SelectValue /></SelectTrigger>
      <SelectContent>{items.map(([key, text]) => <SelectItem key={key} value={key}>{text}</SelectItem>)}</SelectContent>
    </Select>
  </div>
);

const MAX_SLOT = 16;
const countingFields: [string, string][] = [["Entradas", "{entradas}"], ["Saídas", "{saidas}"], ["Total", "{total}"]];
const fieldsOf = (template: string) => new Set(template.match(/\{[^{}\r\n]*\}/g) ?? []);

const TextFields = ({ id, value, docks, onChange }: { id: string; value: OverlayOptions; docks: string[]; onChange: (v: OverlayOptions) => void }) => {
  const text = useRef<HTMLTextAreaElement>(null);
  const insert = (field: string) => {
    const start = text.current?.selectionStart ?? value.template.length;
    const end = text.current?.selectionEnd ?? start;
    onChange({ ...value, template: value.template.slice(0, start) + field + value.template.slice(end) });
    requestAnimationFrame(() => {
      text.current?.focus();
      text.current?.setSelectionRange(start + field.length, start + field.length);
    });
  };
  const used = fieldsOf(value.template).size;
  const last = value.firstSlot + used - 1;
  const buttons = (items: [string, string][]) => items.map(([label, field]) => (
    <Button key={field} type="button" size="sm" variant="outline" className="h-7 px-2 text-xs" title={`Insere ${field}`} onClick={() => insert(field)}>{label}</Button>
  ));
  return (
  <div className="space-y-4">
    <div className="space-y-1.5">
      <Label htmlFor={`${id}-text`}>Texto no vídeo</Label>
      <Textarea ref={text} id={`${id}-text`} rows={5} maxLength={500} className="font-mono text-sm" value={value.template} onChange={(e) => onChange({ ...value, template: e.target.value })} />
      <p className="text-xs text-muted-foreground">Escreva o que quiser. Os botões inserem campos que o coletor atualiza.</p>
      <div className="space-y-2 pt-1">
        <div className="flex flex-wrap items-center gap-2">
          <span className="w-20 text-xs text-muted-foreground">Contagem</span>
          {buttons(countingFields)}
        </div>
        {docks.map((d) => (
          <div key={d} className="flex flex-wrap items-center gap-2">
            <span className="w-20 truncate text-xs text-muted-foreground" title={d}>Doca {d}</span>
            {buttons([["Alarme", `{alarme:${d}}`], ["Tempo", `{tempo:${d}}`]])}
          </div>
        ))}
        {docks.length === 0 && <p className="text-xs text-muted-foreground">Para usar alarme e tempo, vincule um cenário à doca na tela Docas.</p>}
      </div>
    </div>
    <div className="grid gap-4 sm:grid-cols-3">
      <Options id={`${id}-position`} label="Posição" value={value.position} items={positions} onChange={(position) => onChange({ ...value, position })} />
      <Options id={`${id}-color`} label="Cor do texto" value={value.textColor} items={colors} onChange={(textColor) => onChange({ ...value, textColor })} />
      <Options id={`${id}-background`} label="Cor do fundo" value={value.backgroundColor} items={colors} onChange={(backgroundColor) => onChange({ ...value, backgroundColor })} />
      <div className="space-y-1.5">
        <Label htmlFor={`${id}-font`}>Tamanho da fonte</Label>
        <Input id={`${id}-font`} type="number" min={8} max={200} placeholder="padrão da câmera" value={value.fontSize ?? ""}
          onChange={(e) => onChange({ ...value, fontSize: e.target.value ? Number(e.target.value) : null })} />
      </div>
      <div className="space-y-1.5">
        <Label htmlFor={`${id}-slot`}>Primeiro slot (#D)</Label>
        <Input id={`${id}-slot`} type="number" min={1} max={MAX_SLOT} value={value.firstSlot} onChange={(e) => onChange({ ...value, firstSlot: Number(e.target.value) })} />
        <p className={`text-xs ${last > MAX_SLOT ? "text-destructive" : "text-muted-foreground"}`}>
          {used === 0 ? "Texto sem campos não usa slot." : `Usa ${used === 1 ? `#D${value.firstSlot}` : `#D${value.firstSlot} a #D${last}`}; a câmera vai até #D${MAX_SLOT}.`}
        </p>
      </div>
    </div>
  </div>
  );
};

const StateCell = ({ view }: { view: OverlayView }) => (
  <div className="space-y-1">
    <Badge variant={states[view.state].variant}>{states[view.state].label}</Badge>
    {view.lastError && <p className="max-w-xs text-xs text-destructive">{view.lastError}</p>}
    {view.nextAttemptUtc && <p className="text-xs text-muted-foreground">Nova tentativa: {formatUtcBR(view.nextAttemptUtc)}</p>}
    {!view.lastError && view.lastSuccessUtc && <p className="text-xs text-muted-foreground">Enviado: {formatUtcBR(view.lastSuccessUtc)}</p>}
    {view.text && <pre className="rounded bg-muted px-2 py-1 text-xs">{view.text}</pre>}
  </div>
);

const useSaved = (onDone?: () => void) => {
  const qc = useQueryClient();
  return (r: { message: string; data: OverlayOverview | null }) => {
    toast.success(r.message);
    if (r.data) qc.setQueryData(["overlays"], r.data);
    onDone?.();
  };
};

const ruleId = (r: { device: number; scenarioKey: string }) => `${r.device}:${r.scenarioKey}`;

const CameraForm = ({ camera, docks, onClose }: { camera: OverlayCamera; docks: string[]; onClose: () => void }) => {
  const rules = useQuery({ queryKey: ["overlay-rules", camera.cameraId], queryFn: () => collectorApi.overlayRules(camera.cameraId) });
  const [options, setOptions] = useState(camera.overlay.options);
  const [directions, setDirections] = useState<Record<string, CountingDirection>>(
    Object.fromEntries(camera.counters.map((c) => [ruleId(c), c.direction])));

  const known = rules.data ?? [];
  const rows = [
    ...known,
    ...camera.counters.filter((c) => !known.some((k) => ruleId(k) === ruleId(c)))
      .map((c) => ({ device: c.device, scenarioKey: c.scenarioKey, name: null, lastSeenUtc: null, scenarioType: null, countable: true, suggestedDirection: "None" as const })),
  ];
  const saved = useSaved(onClose);
  const discover = useMutation({
    mutationFn: async () => {
      const r = await collectorApi.discoverEvents(camera.cameraId);
      if (r.outcome !== "Ok") throw new Error(r.message);
      return (await rules.refetch()).data?.length ?? 0;
    },
    onSuccess: (n) => { if (n === 0) toast.warning("A câmera não declarou nenhum cenário do Object Analytics."); },
  });
  const save = useMutation({
    mutationFn: () => collectorApi.updateCameraOverlay(camera.cameraId, {
      ...options,
      counters: rows.filter((r) => (directions[ruleId(r)] ?? "None") !== "None")
        .map((r) => ({ device: r.device, scenarioKey: r.scenarioKey, direction: directions[ruleId(r)] })),
    }),
    onSuccess: saved,
  });

  return (
    <>
      <div className="space-y-5">
        <div className="space-y-2">
          <div className="flex items-center justify-between gap-4">
            <div>
              <p className="text-sm font-medium">Regras contadas</p>
              <p className="text-xs text-muted-foreground">Só para exibir entradas, saídas e total.</p>
            </div>
            <Button size="sm" variant="outline" disabled={discover.isPending} onClick={() => discover.mutate()}>
              {discover.isPending ? <Loader2 className="mr-1 h-4 w-4 animate-spin" /> : <RefreshCw className="mr-1 h-4 w-4" />}Buscar na câmera
            </Button>
          </div>
          {discover.error && <ErrorAlert error={discover.error} title="Consulta à câmera falhou" />}
          {rules.isLoading && <Loading />}
          {rules.error && <ErrorAlert error={rules.error} />}
          {rules.data && rows.length === 0 && (
            <p className="text-sm text-muted-foreground">
              Nenhum cenário conhecido. Use “Buscar na câmera”{camera.online ? "" : " ou inicie a coleta: esta câmera está sem coleta, e sem ela não há contagem"}.
            </p>
          )}
          {rows.map((r) => (
            <div key={ruleId(r)} className="flex items-center justify-between gap-4 rounded-md border px-3 py-2">
              <div className="text-sm">
                <span className="font-medium">{r.name || "Sem nome"}</span>
                <span className="ml-2 text-muted-foreground">cenário {r.scenarioKey}{r.device > 1 && `, canal ${r.device}`}</span>
                {r.countable && !r.lastSeenUtc && (
                  <p className="text-xs text-muted-foreground">Ainda sem eventos na coleta. Só conta se for uma regra de contagem por cruzamento de linha.</p>
                )}
                {r.countable && !directions[ruleId(r)] && r.suggestedDirection !== "None" && (
                  <p className="text-xs text-muted-foreground">Pelo nome, parece {r.suggestedDirection === "In" ? "entrada" : "saída"}. Confirme ao lado.</p>
                )}
              </div>
              {!r.countable && !directions[ruleId(r)] ? <span className="text-xs text-muted-foreground">{r.scenarioType}: não conta passagens</span> : <Select value={directions[ruleId(r)] ?? "None"} onValueChange={(v) => setDirections({ ...directions, [ruleId(r)]: v as CountingDirection })}>
                <SelectTrigger className="w-40" aria-label={`Sentido do cenário ${r.scenarioKey}`}><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem value="None">Não contar</SelectItem>
                  <SelectItem value="In">Entrada</SelectItem>
                  <SelectItem value="Out">Saída</SelectItem>
                </SelectContent>
              </Select>}
            </div>
          ))}
        </div>
        <label className="flex items-start gap-2 text-sm">
          <Checkbox checked={options.enabled} onCheckedChange={(v) => setOptions({ ...options, enabled: v === true })} className="mt-0.5" />
          <span>Exibir o texto no vídeo desta câmera<br /><span className="text-xs text-muted-foreground">Desmarcado, as regras acima continuam somadas no resumo do site.</span></span>
        </label>
        {options.enabled && <TextFields id="camera" value={options} docks={docks} onChange={setOptions} />}
        {save.error && <ErrorAlert error={save.error} title="Não foi salvo" />}
      </div>
      <DialogFooter>
        <Button variant="ghost" onClick={onClose}>Cancelar</Button>
        <Button disabled={save.isPending || rules.isLoading} onClick={() => save.mutate()}>
          {save.isPending && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}Salvar
        </Button>
      </DialogFooter>
    </>
  );
};

const GeneralCard = ({ overview }: { overview: OverlayOverview }) => {
  const [resetTime, setResetTime] = useState(overview.resetTime);
  const saved = useSaved();
  const save = useMutation({ mutationFn: (enabled: boolean) => collectorApi.updateOverlays({ enabled, resetTime }), onSuccess: saved });
  const [confirming, setConfirming] = useState(false);
  const reset = useMutation({ mutationFn: collectorApi.resetOverlays, onSuccess: (r) => { setConfirming(false); saved(r); } });
  return (
    <Card>
      <CardHeader className="flex flex-row items-start justify-between space-y-0">
        <div>
          <CardTitle className="text-base">Overlay e contagem de pessoas</CardTitle>
          <CardDescription>
            Calculada neste servidor, sem internet. {overview.enabled ? `Desde ${formatUtcBR(overview.periodStartUtc)}.` : "Só avança com o overlay ligado."}
          </CardDescription>
        </div>
        <Badge variant={overview.enabled ? "default" : "outline"}>{overview.enabled ? "ligado" : "desligado"}</Badge>
      </CardHeader>
      <CardContent className="space-y-4">
        <div className="grid gap-4 sm:grid-cols-3">
          <Stat label="Entradas" value={formatNumber(overview.entries)} />
          <Stat label="Saídas" value={formatNumber(overview.exits)} />
          <Stat label="Total atual" value={overview.total < 0 ? "--" : formatNumber(overview.total)} emphasis={overview.total < 0 ? "warn" : undefined} />
        </div>
        {overview.total < 0 && (
          <Alert>
            <AlertTitle>Há mais saídas do que entradas</AlertTitle>
            <AlertDescription>
              Diferença de {formatNumber(-overview.total)}. Confira o sentido das regras e se havia pessoas no local quando a contagem recomeçou. No vídeo, o total aparece como “--”.
            </AlertDescription>
          </Alert>
        )}
        <div className="flex flex-wrap items-end gap-3">
          <div className="space-y-1.5">
            <Label htmlFor="reset">A contagem recomeça às</Label>
            <Input id="reset" type="time" className="w-36" value={resetTime} onChange={(e) => setResetTime(e.target.value)} />
          </div>
          {resetTime !== overview.resetTime && <Button variant="outline" disabled={save.isPending} onClick={() => save.mutate(overview.enabled)}>Salvar horário</Button>}
          <Button variant={overview.enabled ? "outline" : "default"} disabled={save.isPending} onClick={() => save.mutate(!overview.enabled)}>
            {save.isPending && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}{overview.enabled ? "Desligar overlay" : "Ligar overlay"}
          </Button>
          <Button variant="outline" onClick={() => setConfirming(true)}><RotateCcw className="mr-1 h-4 w-4" />Zerar agora</Button>
        </div>
        <Dialog open={confirming} onOpenChange={setConfirming}>
          <DialogContent>
            <DialogHeader>
              <DialogTitle>Zerar a contagem?</DialogTitle>
              <DialogDescription>
                Entradas, saídas e total voltam a zero em todas as câmeras e no resumo. Não dá para desfazer. Os eventos gravados não são apagados.
              </DialogDescription>
            </DialogHeader>
            {reset.error && <ErrorAlert error={reset.error} title="Não foi zerado" />}
            <DialogFooter>
              <Button variant="ghost" onClick={() => setConfirming(false)}>Cancelar</Button>
              <Button disabled={reset.isPending} onClick={() => reset.mutate()}>
                {reset.isPending && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}Zerar
              </Button>
            </DialogFooter>
          </DialogContent>
        </Dialog>
        {save.error && <ErrorAlert error={save.error} title="Não foi salvo" />}
      </CardContent>
    </Card>
  );
};

const SummaryCard = ({ overview }: { overview: OverlayOverview }) => {
  const [cameraId, setCameraId] = useState(overview.summaryCameraId ? String(overview.summaryCameraId) : NONE);
  const [options, setOptions] = useState(overview.summary.options);
  const saved = useSaved();
  const save = useMutation({
    mutationFn: () => collectorApi.updateSummaryOverlay({ ...options, cameraId: cameraId === NONE ? null : Number(cameraId) }),
    onSuccess: saved,
  });
  return (
    <Card>
      <CardHeader>
        <CardTitle className="text-base">Resumo do site</CardTitle>
        <CardDescription>Soma de todas as câmeras com regra contada, escrita no vídeo de uma câmera escolhida.</CardDescription>
      </CardHeader>
      <CardContent className="space-y-4">
        <div className="grid gap-6 md:grid-cols-[1fr_auto]">
          <div className="max-w-sm">
            <Options id="summary-camera" label="Câmera do resumo" value={cameraId} onChange={setCameraId}
              items={[[NONE, "Nenhuma"], ...overview.cameras.map((c): [string, string] => [String(c.cameraId), c.name])]} />
          </div>
          {overview.summaryCameraId && <StateCell view={overview.summary} />}
        </div>
        {cameraId !== NONE && <TextFields id="summary" value={options} docks={overview.docks} onChange={setOptions} />}
        {save.error && <ErrorAlert error={save.error} title="Não foi salvo" />}
        <Button disabled={save.isPending} onClick={() => save.mutate()}>
          {save.isPending && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}Salvar resumo
        </Button>
      </CardContent>
    </Card>
  );
};

/** Textos escritos no vídeo das câmeras. */
const Overlays = () => {
  const qc = useQueryClient();
  const overview = useQuery({ queryKey: ["overlays"], queryFn: collectorApi.overlays, refetchInterval: 3000 });
  const [editing, setEditing] = useState<OverlayCamera | null>(null);
  const test = useMutation({
    mutationFn: collectorApi.testOverlay,
    onSuccess: (r) => toast.success(r.message),
    onSettled: () => qc.invalidateQueries({ queryKey: ["overlays"] }),
  });

  if (overview.isLoading) return <Loading />;
  if (!overview.data) return <ErrorAlert error={overview.error} />;
  const o = overview.data;

  return (
    <>
      <PageHeader title="Overlay" description="Escreve no vídeo das câmeras a contagem de pessoas, o alarme e o tempo das docas ou um texto livre." />
      <div className="space-y-6">
        {overview.error && <ErrorAlert error={overview.error} title="Sem atualização" />}
        <GeneralCard overview={o} />
        <Card>
          <CardHeader>
            <CardTitle className="text-base">Câmeras</CardTitle>
            <CardDescription>Cada câmera tem o próprio texto. O usuário da câmera precisa do perfil Operador.</CardDescription>
          </CardHeader>
          <CardContent>
            {test.error && <div className="mb-4"><ErrorAlert error={test.error} title="Teste do overlay falhou" /></div>}
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>Câmera</TableHead>
                  <TableHead className="text-right">Entradas</TableHead>
                  <TableHead className="text-right">Saídas</TableHead>
                  <TableHead className="text-right">Total</TableHead>
                  <TableHead>Overlay</TableHead>
                  <TableHead />
                </TableRow>
              </TableHeader>
              <TableBody>
                {o.cameras.length === 0 && <TableRow><TableCell colSpan={6} className="py-6 text-center text-muted-foreground">Nenhuma câmera cadastrada.</TableCell></TableRow>}
                {o.cameras.map((c) => (
                  <TableRow key={c.cameraId}>
                    <TableCell>
                      <p className="font-medium">{c.name}</p>
                      <p className="text-xs text-muted-foreground">{c.online ? "coleta ativa" : "sem coleta"}{c.counters.length === 0 && " · nenhuma regra contada"}</p>
                    </TableCell>
                    {[c.entries, c.exits, c.total].map((v, i) => (
                      <TableCell key={i} className="text-right tabular-nums">{c.counters.length ? formatNumber(v) : "—"}</TableCell>
                    ))}
                    <TableCell><StateCell view={c.overlay} /></TableCell>
                    <TableCell>
                      <div className="flex justify-end gap-2">
                        <Button size="sm" variant="outline" disabled={test.isPending} onClick={() => test.mutate(c.cameraId)}>
                          {test.isPending && test.variables === c.cameraId ? <Loader2 className="mr-1 h-4 w-4 animate-spin" /> : <PlugZap className="mr-1 h-4 w-4" />}Testar
                        </Button>
                        <Button size="sm" onClick={() => setEditing(c)}><Settings2 className="mr-1 h-4 w-4" />Configurar</Button>
                      </div>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </CardContent>
        </Card>
        <SummaryCard overview={o} />
      </div>
      <Dialog open={!!editing} onOpenChange={(v) => !v && setEditing(null)}>
        <DialogContent className="max-h-[90vh] max-w-2xl overflow-y-auto">
          <DialogHeader>
            <DialogTitle>{editing?.name}</DialogTitle>
            <DialogDescription>Escolha o texto e como ele aparece no vídeo.</DialogDescription>
          </DialogHeader>
          {editing && <CameraForm key={editing.cameraId} camera={editing} docks={o.docks} onClose={() => setEditing(null)} />}
        </DialogContent>
      </Dialog>
    </>
  );
};

export default Overlays;
