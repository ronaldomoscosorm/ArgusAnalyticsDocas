import { useMemo, useState } from "react";
import { Link, useNavigate } from "react-router-dom";
import { useMutation, useQuery } from "@tanstack/react-query";
import { toast } from "sonner";
import { AlertTriangle, CheckCircle2, ListTree, Loader2, XCircle } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Checkbox } from "@/components/ui/checkbox";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { RadioGroup, RadioGroupItem } from "@/components/ui/radio-group";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Textarea } from "@/components/ui/textarea";
import { ErrorAlert, Loading, PageHeader } from "@/components/common/Feedback";
import { collectorApi } from "@/lib/collectorApi";
import { formatUtcBR } from "@/lib/dateBR";
import type { DurationMode, EventDeclaration, StartSessionRequest, TopicFilterCheck } from "@/lib/types";
import { onlyCameras } from "@/lib/types";

const profiles = [
  { value: "Operacional", hint: "Threshold, EventInterval e demais eventos selecionados do Object Analytics." },
  { value: "Diagnóstico", hint: "Eventos escolhidos pelo usuário; permite incluir xinternal_data." },
  { value: "Rastreamento", hint: "Frames estruturados de analytics (analytics=polygon), se suportados pela câmera." },
];

const units = { m: ["minuto(s)", 1], h: ["hora(s)", 60], d: ["dia(s)", 1440] } as const;
type Unit = keyof typeof units;

const TopicPicker = ({ declarations, selected, onAdd }: { declarations: EventDeclaration[]; selected: string[]; onAdd: (filters: string[]) => void }) => {
  const [open, setOpen] = useState(false);
  const [search, setSearch] = useState("");
  const [picked, setPicked] = useState<string[]>([]);
  const available = declarations.filter((d) => d.filterExpression && !selected.includes(d.filterExpression));
  const q = search.trim().toLowerCase();
  const shown = available.filter((d) => !q || d.topic.toLowerCase().includes(q) || d.niceName?.toLowerCase().includes(q));
  const toggle = (f: string) => setPicked((p) => (p.includes(f) ? p.filter((x) => x !== f) : [...p, f]));

  return (
    <Dialog open={open} onOpenChange={(v) => { setOpen(v); if (!v) { setPicked([]); setSearch(""); } }}>
      <Button type="button" size="sm" variant="outline" onClick={() => setOpen(true)}>
        <ListTree className="mr-1 h-4 w-4" />Escolher dos eventos declarados ({declarations.length})
      </Button>
      <DialogContent className="max-w-2xl">
        <DialogHeader>
          <DialogTitle>Eventos declarados pela câmera</DialogTitle>
          <DialogDescription>Cada evento escolhido entra como uma linha de filtro, exatamente com o tópico declarado.</DialogDescription>
        </DialogHeader>
        <Input placeholder="Filtrar por tópico ou nome" value={search} onChange={(e) => setSearch(e.target.value)} />
        <div className="max-h-80 space-y-1 overflow-y-auto">
          {shown.map((d) => (
            <label key={d.topic} className="flex cursor-pointer items-start gap-2 rounded-md p-2 hover:bg-muted">
              <Checkbox checked={picked.includes(d.filterExpression!)} onCheckedChange={() => toggle(d.filterExpression!)} className="mt-0.5" />
              <span className="min-w-0">
                <span className="block text-sm">{d.niceName ?? "sem nome amigável"}{d.isProperty && <span className="text-xs text-muted-foreground"> · com estado</span>}</span>
                <span className="block break-all font-mono text-xs text-muted-foreground">{d.filterExpression}</span>
              </span>
            </label>
          ))}
          {shown.length === 0 && <p className="py-6 text-center text-sm text-muted-foreground">Nenhum evento.</p>}
        </div>
        <DialogFooter>
          <Button disabled={picked.length === 0} onClick={() => { onAdd(picked); setOpen(false); setPicked([]); }}>Adicionar {picked.length || ""}</Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};

const TopicCheck = ({ check }: { check: TopicFilterCheck }) => (
  <ul className="space-y-1">
    {check.filters.map((f) => (
      <li key={f.input} className="text-xs">
        <span className="flex items-start gap-1">
          {f.error ? <XCircle className="h-3.5 w-3.5 shrink-0 text-destructive" />
            : check.snapshotId !== null && f.matchedTopics.length === 0 ? <AlertTriangle className="h-3.5 w-3.5 shrink-0 text-amber-600" />
            : check.snapshotId !== null ? <CheckCircle2 className="h-3.5 w-3.5 shrink-0 text-emerald-600" />
            : <AlertTriangle className="h-3.5 w-3.5 shrink-0 text-amber-600" />}
          <span className="break-all font-mono">{f.normalized ?? f.input}</span>
        </span>
        <span className="ml-5 block text-muted-foreground">
          {f.error ? <span className="text-destructive">{f.error}</span>
            : check.snapshotId === null ? "não conferido (sem descoberta)"
            : f.matchedTopics.length === 0 ? <span className="text-amber-700">nenhum tópico declarado corresponde</span>
            : `${f.matchedTopics.length} tópico(s) declarado(s)`}
          {f.normalized && f.normalized !== f.input && " · convertido para a sintaxe do eventtopic"}
        </span>
      </li>
    ))}
  </ul>
);

const SummaryRow = ({ label, children }: { label: string; children: React.ReactNode }) => (
  <div className="grid grid-cols-[10rem_1fr] gap-3 border-b py-2 text-sm last:border-0">
    <div className="text-muted-foreground">{label}</div>
    <div>{children}</div>
  </div>
);

/** Formulário de nova coleta, com revisão obrigatória da política antes de iniciar. */
const NewSession = () => {
  const navigate = useNavigate();
  const cameras = useQuery({ queryKey: ["cameras"], queryFn: collectorApi.cameras, select: onlyCameras });

  const [cameraId, setCameraId] = useState<string>("");
  const [profile, setProfile] = useState("Operacional");
  const [mode, setMode] = useState<DurationMode>("Duration");
  const [amount, setAmount] = useState("10");
  const [unit, setUnit] = useState<Unit>("m");
  const [until, setUntil] = useState("");
  const [retentionMode, setRetentionMode] = useState<"days" | "none">("days");
  const [retentionDays, setRetentionDays] = useState("30");
  const [topicsText, setTopicsText] = useState("");
  const [analytics, setAnalytics] = useState(false);
  const [xinternal, setXinternal] = useState(false);
  const [reviewing, setReviewing] = useState(false);
  const [acknowledged, setAcknowledged] = useState(false);

  const topics = useMemo(() => topicsText.split("\n").map((t) => t.trim()).filter(Boolean), [topicsText]);
  const camera = cameras.data?.find((c) => String(c.id) === cameraId);
  const declarations = useQuery({
    queryKey: ["event-declarations", Number(cameraId)],
    queryFn: () => collectorApi.eventDeclarations(Number(cameraId)),
    enabled: !!cameraId,
  });
  const check = useQuery({
    queryKey: ["topic-check", cameraId, topics],
    queryFn: () => collectorApi.checkTopics(Number(cameraId), topics),
    enabled: reviewing && !!cameraId && topics.length > 0,
    staleTime: 0,
  });
  const invalidTopics = check.data?.filters.some((f) => f.error) ?? false;
  const needsAck = !!check.data && !invalidTopics &&
    (check.data.snapshotId === null || check.data.filters.some((f) => f.matchedTopics.length === 0));
  const topicsBlocked = topics.length > 0 && (!check.data || invalidTopics || (needsAck && !acknowledged));

  const validation = useMemo(() => {
    if (!camera) return "Selecione a câmera.";
    if (mode === "Duration" && !(Number(amount) > 0 && Number.isInteger(Number(amount)))) return "Informe a duração em número inteiro maior que zero.";
    if (mode === "UntilTime" && !until) return "Informe o horário final.";
    if (mode === "UntilTime" && new Date(`${until}:00-03:00`).getTime() <= Date.now()) return "O horário final deve estar no futuro.";
    if (retentionMode === "days" && !(Number(retentionDays) >= 1 && Number.isInteger(Number(retentionDays)))) return "A retenção deve ser de pelo menos 1 dia.";
    return null;
  }, [camera, mode, amount, until, retentionMode, retentionDays]);

  const request: StartSessionRequest | null = validation ? null : {
    cameraId: Number(cameraId),
    profile,
    durationMode: mode,
    durationMinutes: mode === "Duration" ? Number(amount) * units[unit][1] : undefined,
    until: mode === "UntilTime" ? until : undefined,
    retentionDays: retentionMode === "days" ? Number(retentionDays) : undefined,
    noAutomaticDeletion: retentionMode === "none",
    includeAnalyticsPolygon: analytics,
    eventTopics: topics,
    includeXInternalData: xinternal,
  };

  const start = useMutation({
    mutationFn: collectorApi.startSession,
    onSuccess: (s) => {
      toast.success(`Coleta ${s.id} registrada; o serviço inicia a captura em poucos segundos.`);
      navigate(`/sessoes/${s.id}`);
    },
  });

  const onProfile = (value: string) => {
    setProfile(value);
    setAnalytics(value === "Rastreamento");
    if (value !== "Diagnóstico") setXinternal(false);
  };

  const durationText = mode === "Duration" ? `${amount} ${units[unit][0]} a partir da confirmação`
    : mode === "UntilTime" ? `até ${until.split("T")[0]?.split("-").reverse().join("/")} ${until.split("T")[1] ?? ""} (horário de Brasília)`
    : "contínua, até encerramento manual";

  if (cameras.isLoading) return <Loading />;
  if (cameras.error) return <ErrorAlert error={cameras.error} />;

  return (
    <>
      <PageHeader title="Nova coleta" description="Duração da coleta e prazo de retenção são independentes. Reconexões não estendem o prazo." />
      {cameras.data?.length === 0 && (
        <ErrorAlert title="Nenhuma câmera cadastrada" error={new Error("Cadastre uma câmera antes de iniciar a coleta.")} />
      )}
      <div className="grid gap-6 lg:grid-cols-2">
        <Card>
          <CardHeader><CardTitle>Origem e conteúdo</CardTitle></CardHeader>
          <CardContent className="space-y-5">
            <div className="space-y-1.5">
              <Label>Câmera</Label>
              <Select value={cameraId} onValueChange={setCameraId}>
                <SelectTrigger><SelectValue placeholder="Selecione" /></SelectTrigger>
                <SelectContent>
                  {cameras.data?.map((c) => <SelectItem key={c.id} value={String(c.id)}>{c.name} ({c.host})</SelectItem>)}
                </SelectContent>
              </Select>
              {camera && !camera.credentialUserName && (
                <p className="text-xs text-amber-700">Câmera sem credencial cadastrada: a conexão deve falhar na autenticação. <Link className="underline" to="/cameras">Cadastrar</Link></p>
              )}
            </div>
            <div className="space-y-1.5">
              <Label>Perfil</Label>
              <Select value={profile} onValueChange={onProfile}>
                <SelectTrigger><SelectValue /></SelectTrigger>
                <SelectContent>{profiles.map((p) => <SelectItem key={p.value} value={p.value}>{p.value}</SelectItem>)}</SelectContent>
              </Select>
              <p className="text-xs text-muted-foreground">{profiles.find((p) => p.value === profile)?.hint}</p>
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="topics">Tópicos (um por linha, enviados no parâmetro eventtopic)</Label>
              <Textarea id="topics" rows={4} className="font-mono text-xs" value={topicsText} onChange={(e) => setTopicsText(e.target.value)}
                placeholder="axis:CameraApplicationPlatform/ObjectAnalytics//." />
              {cameraId && declarations.data && declarations.data.declarations.length > 0 && (
                <div className="flex flex-wrap items-center gap-2">
                  <TopicPicker declarations={declarations.data.declarations} selected={topics}
                    onAdd={(f) => setTopicsText((t) => [...t.split("\n").map((x) => x.trim()).filter(Boolean), ...f].join("\n"))} />
                  <span className="text-xs text-muted-foreground">descoberta de {formatUtcBR(declarations.data.discoveredAtUtc)}</span>
                </div>
              )}
              {cameraId && declarations.isSuccess && !declarations.data && (
                <p className="text-xs text-amber-700">
                  Câmera sem descoberta de eventos: os filtros não podem ser conferidos. <Link className="underline" to={`/cameras/${cameraId}/eventos`}>Consultar eventos declarados</Link>
                </p>
              )}
              {topics.length === 0
                ? <p className="flex items-center gap-1 text-xs text-amber-700"><AlertTriangle className="h-3.5 w-3.5" />Sem tópicos, a câmera envia todos os eventos.</p>
                : <p className="text-xs text-muted-foreground">Termine com //. para incluir subtópicos. tns1:/tnsaxis: são convertidos para onvif:/axis:, como a câmera espera.</p>}
            </div>
            <div className="flex items-start gap-2">
              <Checkbox id="analytics" checked={analytics} onCheckedChange={(v) => setAnalytics(v === true)} />
              <div className="grid gap-0.5"><Label htmlFor="analytics">Incluir frames de cena (analytics=polygon)</Label>
                <span className="text-xs text-muted-foreground">Validar na câmera: ausência de tt:Frame não significa rastreamento funcional.</span></div>
            </div>
            <div className="flex items-start gap-2">
              <Checkbox id="xinternal" checked={xinternal} onCheckedChange={(v) => setXinternal(v === true)} />
              <div className="grid gap-0.5"><Label htmlFor="xinternal">Incluir xinternal_data (SVG)</Label>
                <span className="text-xs text-muted-foreground">Desmarcado: mensagens só com SVG não são gravadas e aparecem como "excluídas".</span></div>
            </div>
          </CardContent>
        </Card>

        <Card>
          <CardHeader><CardTitle>Duração e retenção</CardTitle><CardDescription>Horários em America/Sao_Paulo.</CardDescription></CardHeader>
          <CardContent className="space-y-6">
            <RadioGroup value={mode} onValueChange={(v) => setMode(v as DurationMode)} className="space-y-3">
              <div className="flex flex-wrap items-center gap-2">
                <RadioGroupItem value="Duration" id="m-dur" /><Label htmlFor="m-dur" className="w-28">Por duração</Label>
                <Input type="number" min={1} className="w-24" value={amount} disabled={mode !== "Duration"} onChange={(e) => setAmount(e.target.value)} />
                <Select value={unit} onValueChange={(v) => setUnit(v as Unit)} disabled={mode !== "Duration"}>
                  <SelectTrigger className="w-36"><SelectValue /></SelectTrigger>
                  <SelectContent>{(Object.keys(units) as Unit[]).map((u) => <SelectItem key={u} value={u}>{units[u][0]}</SelectItem>)}</SelectContent>
                </Select>
              </div>
              <div className="flex flex-wrap items-center gap-2">
                <RadioGroupItem value="UntilTime" id="m-until" /><Label htmlFor="m-until" className="w-28">Até um horário</Label>
                <Input type="datetime-local" className="w-60" value={until} disabled={mode !== "UntilTime"} onChange={(e) => setUntil(e.target.value)} />
              </div>
              <div className="flex items-center gap-2">
                <RadioGroupItem value="Continuous" id="m-cont" /><Label htmlFor="m-cont">Contínua, até encerrar manualmente</Label>
              </div>
            </RadioGroup>

            <div className="space-y-3">
              <Label className="text-sm font-semibold">Retenção dos registros (pelo horário de recebimento)</Label>
              <RadioGroup value={retentionMode} onValueChange={(v) => setRetentionMode(v as "days" | "none")} className="space-y-3">
                <div className="flex items-center gap-2">
                  <RadioGroupItem value="days" id="r-days" /><Label htmlFor="r-days">Manter por</Label>
                  <Input type="number" min={1} className="w-24" value={retentionDays} disabled={retentionMode !== "days"} onChange={(e) => setRetentionDays(e.target.value)} />
                  <span className="text-sm">dias</span>
                </div>
                <div className="flex items-center gap-2"><RadioGroupItem value="none" id="r-none" /><Label htmlFor="r-none">Sem exclusão automática</Label></div>
              </RadioGroup>
              <p className="text-xs text-muted-foreground">Exportações são cópias independentes e não são apagadas pela limpeza.</p>
            </div>

            {validation && cameraId && <p className="text-sm text-destructive">{validation}</p>}
            <Button className="w-full" disabled={!!validation} onClick={() => { setAcknowledged(false); setReviewing(true); }}>Revisar política e iniciar</Button>
          </CardContent>
        </Card>
      </div>

      <Dialog open={reviewing} onOpenChange={setReviewing}>
        <DialogContent className="max-w-xl">
          <DialogHeader>
            <DialogTitle>Confirmar coleta</DialogTitle>
            <DialogDescription>O prazo começa ao confirmar e não é estendido por reconexões. Encerrar a coleta não apaga dados.</DialogDescription>
          </DialogHeader>
          <div>
            <SummaryRow label="Câmera">{camera?.name} ({camera?.host})</SummaryRow>
            <SummaryRow label="Perfil">{profile}</SummaryRow>
            <SummaryRow label="Duração">{durationText}</SummaryRow>
            <SummaryRow label="Retenção">{retentionMode === "days" ? `${retentionDays} dias pelo horário de recebimento` : "sem exclusão automática"}</SummaryRow>
            <SummaryRow label="Tópicos">
              {topics.length === 0 ? <span className="text-amber-700">TODOS os eventos da câmera (sem filtro)</span>
                : check.isLoading ? <Loading />
                : check.error ? <ErrorAlert error={check.error} />
                : check.data && <TopicCheck check={check.data} />}
            </SummaryRow>
            <SummaryRow label="Frames de cena">{analytics ? "sim (analytics=polygon)" : "não"}</SummaryRow>
            <SummaryRow label="xinternal_data">{xinternal ? "incluído" : "excluído (contado como excluído)"}</SummaryRow>
          </div>
          {invalidTopics && <p className="text-sm text-destructive">Corrija os filtros com sintaxe inválida antes de iniciar.</p>}
          {needsAck && (
            <label className="flex items-start gap-2 rounded-md border border-amber-300 bg-amber-50 p-3 text-sm text-amber-900">
              <Checkbox checked={acknowledged} onCheckedChange={(v) => setAcknowledged(v === true)} className="mt-0.5" />
              <span>
                {check.data?.snapshotId === null
                  ? "Os filtros não foram conferidos com os eventos declarados pela câmera."
                  : "Há filtro que não corresponde a nenhum evento declarado: ele pode não receber nada."}
                {" "}Iniciar mesmo assim.
              </span>
            </label>
          )}
          {start.error && <ErrorAlert error={start.error} title="Coleta não iniciada" />}
          <DialogFooter>
            <Button variant="outline" onClick={() => setReviewing(false)}>Voltar</Button>
            <Button disabled={!request || start.isPending || topicsBlocked} onClick={() => request && start.mutate(request)}>
              {start.isPending && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}Iniciar coleta
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </>
  );
};

export default NewSession;
