import { useState } from "react";
import { Link } from "react-router-dom";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { toast } from "sonner";
import { KeyRound, Lightbulb, ListTree, Loader2, Plus, ShieldAlert, ShieldCheck, Stethoscope, Video } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Card } from "@/components/ui/card";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Textarea } from "@/components/ui/textarea";
import { Checkbox } from "@/components/ui/checkbox";
import { Separator } from "@/components/ui/separator";
import { Label } from "@/components/ui/label";
import { Badge } from "@/components/ui/badge";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ErrorAlert, Loading, PageHeader } from "@/components/common/Feedback";
import { StepBadge } from "@/components/common/StatusBadges";
import { collectorApi } from "@/lib/collectorApi";
import { formatUtcBR } from "@/lib/dateBR";
import type { Camera, CameraTest, PresentedCertificate, TestStepStatus } from "@/lib/types";

const cameraSchema = z.object({
  name: z.string().trim().min(1, "Informe o nome.").max(100),
  host: z.string().trim().min(1, "Informe o host ou IP.").max(255),
  rtspPort: z.coerce.number().int().min(1).max(65535),
  httpsPort: z.coerce.number().int().min(1).max(65535),
  kind: z.enum(["Camera", "Signal"]),
});
type CameraForm = z.infer<typeof cameraSchema>;

const credentialSchema = z.object({
  userName: z.string().trim().min(1, "Informe o usuário.").max(100),
  password: z.string().min(1, "Informe a senha."),
});
type CredentialForm = z.infer<typeof credentialSchema>;

const FieldError = ({ message }: { message?: string }) => (message ? <p className="text-xs text-destructive">{message}</p> : null);

const NewCameraDialog = ({ open, onOpenChange }: { open: boolean; onOpenChange: (v: boolean) => void }) => {
  const qc = useQueryClient();
  const form = useForm<CameraForm>({ resolver: zodResolver(cameraSchema), defaultValues: { name: "", host: "", rtspPort: 554, httpsPort: 443, kind: "Camera" } });
  const create = useMutation({
    mutationFn: collectorApi.createCamera,
    onSuccess: (c) => {
      toast.success(`${c.kind === "Signal" ? "Sinalizador" : "Câmera"} ${c.name} cadastrado. Cadastre a credencial em seguida.`);
      qc.invalidateQueries({ queryKey: ["cameras"] });
      form.reset();
      onOpenChange(false);
    },
  });

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>Nova câmera</DialogTitle>
          <DialogDescription>Endereço e portas são editáveis; os valores padrão são os da AXIS P3285-LVE.</DialogDescription>
        </DialogHeader>
        <form className="space-y-4" onSubmit={form.handleSubmit((v) => create.mutate(v))}>
          <div className="space-y-1.5">
            <Label htmlFor="kind">Tipo</Label>
            <Select value={form.watch("kind")} onValueChange={(v) => form.setValue("kind", v as CameraForm["kind"])}>
              <SelectTrigger id="kind"><SelectValue /></SelectTrigger>
              <SelectContent>
                <SelectItem value="Camera">Câmera (coleta e analíticos)</SelectItem>
                <SelectItem value="Signal">Sinalizador (ex.: AXIS D4200-VE)</SelectItem>
              </SelectContent>
            </Select>
            {form.watch("kind") === "Signal" && (
              <p className="text-xs text-muted-foreground">Sinalizador não tem coleta: só recebe a cor das docas. Use um usuário do aparelho com permissão para sirene e luz.</p>
            )}
          </div>
          <div className="space-y-1.5"><Label htmlFor="name">Nome</Label><Input id="name" placeholder="Doca P3285" {...form.register("name")} /><FieldError message={form.formState.errors.name?.message} /></div>
          <div className="space-y-1.5"><Label htmlFor="host">Host / IP</Label><Input id="host" placeholder="172.16.0.222" {...form.register("host")} /><FieldError message={form.formState.errors.host?.message} /></div>
          <div className="grid grid-cols-2 gap-4">
            <div className="space-y-1.5"><Label htmlFor="rtsp">Porta RTSP</Label><Input id="rtsp" type="number" {...form.register("rtspPort")} /></div>
            <div className="space-y-1.5"><Label htmlFor="https">Porta HTTPS</Label><Input id="https" type="number" {...form.register("httpsPort")} /></div>
          </div>
          {create.error && <ErrorAlert error={create.error} title="Cadastro recusado" />}
          <DialogFooter>
            <Button type="submit" disabled={create.isPending}>{create.isPending && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}Cadastrar</Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
};

const CredentialDialog = ({ camera, onClose }: { camera: Camera | null; onClose: () => void }) => {
  const qc = useQueryClient();
  const form = useForm<CredentialForm>({ resolver: zodResolver(credentialSchema), values: { userName: camera?.credentialUserName ?? "", password: "" } });
  const save = useMutation({
    mutationFn: (v: CredentialForm) => collectorApi.setCredential(camera!.id, v),
    onSuccess: () => {
      toast.success("Credencial gravada.");
      qc.invalidateQueries({ queryKey: ["cameras"] });
      form.reset({ userName: "", password: "" });
      onClose();
    },
  });

  return (
    <Dialog open={!!camera} onOpenChange={(v) => !v && onClose()}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>Credencial — {camera?.name}</DialogTitle>
          <DialogDescription>A senha é cifrada no servidor e não pode ser lida de volta por esta tela.</DialogDescription>
        </DialogHeader>
        <form className="space-y-4" onSubmit={form.handleSubmit((v) => save.mutate(v))} autoComplete="off">
          <div className="space-y-1.5"><Label htmlFor="user">Usuário</Label><Input id="user" autoComplete="off" {...form.register("userName")} /><FieldError message={form.formState.errors.userName?.message} /></div>
          <div className="space-y-1.5"><Label htmlFor="pwd">Senha</Label><Input id="pwd" type="password" autoComplete="new-password" {...form.register("password")} /><FieldError message={form.formState.errors.password?.message} /></div>
          {save.error && <ErrorAlert error={save.error} title="Não foi possível gravar" />}
          <DialogFooter>
            <Button type="submit" disabled={save.isPending}>{save.isPending && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}Gravar</Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
};

const Steps = ({ steps }: { steps: ReadonlyArray<readonly [string, TestStepStatus]> }) => (
  <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
    {steps.map(([label, status]) => (
      <div key={label} className="rounded-md border p-3">
        <div className="mb-2 text-xs text-muted-foreground">{label}</div>
        <StepBadge status={status} />
      </div>
    ))}
  </div>
);

const fingerprint = (hex: string) => hex.match(/.{2}/g)?.join(":") ?? hex;

const CertificateDetails = ({ cert }: { cert: PresentedCertificate }) => (
  <div className="space-y-1 rounded-md border bg-muted/30 p-3 text-xs">
    <div><span className="text-muted-foreground">Titular:</span> {cert.subject}</div>
    <div><span className="text-muted-foreground">Emissor:</span> {cert.issuer}</div>
    <div><span className="text-muted-foreground">Validade:</span> {formatUtcBR(cert.notBeforeUtc)} → {formatUtcBR(cert.notAfterUtc)}</div>
    <div><span className="text-muted-foreground">Vale para:</span> {cert.subjectAlternativeNames.length ? cert.subjectAlternativeNames.join(", ") : "nenhum nome alternativo"}</div>
    <div className="break-all font-mono"><span className="font-sans text-muted-foreground">SHA-256:</span> {fingerprint(cert.sha256Fingerprint)}</div>
    {cert.validationErrors.length > 0 && (
      <ul className="list-inside list-disc pt-1 text-destructive">{cert.validationErrors.map((e) => <li key={e}>{e}</li>)}</ul>
    )}
  </div>
);

const TestResultDialog = ({ camera, result, onClose, onTrust }: {
  camera: Camera | null; result: CameraTest | null; onClose: () => void; onTrust: (pem: string) => void;
}) => (
  <Dialog open={!!result} onOpenChange={(v) => !v && onClose()}>
    <DialogContent className="max-w-2xl">
      <DialogHeader>
        <DialogTitle>Teste de conexão — {camera?.name}</DialogTitle>
        <DialogDescription>Cada etapa só aparece como OK com resposta real da câmera.</DialogDescription>
      </DialogHeader>
      {result && (
        <div className="space-y-6">
          <section className="space-y-3">
            <h3 className="text-sm font-semibold">RTSP — transporte da coleta <span className="break-all font-mono text-xs font-normal text-muted-foreground">{camera?.kind === "Signal" ? "" : result.rtsp.uri}</span></h3>
            {camera?.kind !== "Signal" && <Steps steps={[["Rede", result.rtsp.network], ["Autenticação", result.rtsp.authentication], ["Track de metadados", result.rtsp.metadataTrack]]} />}
            <p className="text-sm">{result.rtsp.message}</p>
            {result.rtsp.tracks.length > 0 && (
              <ul className="space-y-0.5 font-mono text-xs">{result.rtsp.tracks.map((t) => <li key={t}>{t}</li>)}</ul>
            )}
          </section>
          <Separator />
          <section className="space-y-3">
            <h3 className="text-sm font-semibold">HTTPS — API VAPIX <span className="font-mono text-xs font-normal text-muted-foreground">{result.https.url}</span></h3>
            <Steps steps={[["Rede", result.https.network], ["Certificado", result.https.certificate], ["Autenticação", result.https.authentication], ["API", result.https.api]]} />
            <p className="text-sm">{result.https.message}</p>
            {(result.https.model || result.https.firmware) && (
              <p className="text-xs text-muted-foreground">{result.https.model}{result.https.firmware && ` · firmware ${result.https.firmware}`}</p>
            )}
            {result.https.presentedCertificate && <CertificateDetails cert={result.https.presentedCertificate} />}
            {result.https.presentedCertificate && result.https.certificate !== "Ok" && (
              <div className="flex items-center justify-between gap-3 rounded-md border border-amber-300 bg-amber-50 p-3 text-xs text-amber-900">
                <span>Se a impressão SHA-256 acima for a mesma exibida na câmera, cadastre este certificado como confiável.</span>
                <Button size="sm" variant="outline" onClick={() => onTrust(result.https.presentedCertificate!.pem)}>Usar este certificado</Button>
              </div>
            )}
            {result.https.apis.length > 0 && (
              <details className="text-xs">
                <summary className="cursor-pointer text-muted-foreground">{result.https.apis.length} API(s) informadas pela câmera</summary>
                <ul className="mt-1 columns-2 font-mono">{result.https.apis.map((a) => <li key={a}>{a}</li>)}</ul>
              </details>
            )}
          </section>
        </div>
      )}
    </DialogContent>
  </Dialog>
);

type CertMode = "keep" | "replace" | "remove";

const TlsDialog = ({ target, onClose }: { target: { camera: Camera; pem?: string } | null; onClose: () => void }) => {
  const qc = useQueryClient();
  const camera = target?.camera;
  const [pem, setPem] = useState("");
  const [mode, setMode] = useState<CertMode>("keep");
  const [ignore, setIgnore] = useState(false);
  const [lastTarget, setLastTarget] = useState(target);
  if (target !== lastTarget) {
    setLastTarget(target);
    setPem(target?.pem ?? "");
    setMode(target?.pem || !target?.camera.hasTrustedCertificate ? "replace" : "keep");
    setIgnore(target?.camera.ignoreCertificateValidation ?? false);
  }

  const save = useMutation({
    mutationFn: () => collectorApi.configureTls(camera!.id, {
      trustedCertificatePem: mode === "replace" && pem.trim() ? pem.trim() : null,
      removeTrustedCertificate: mode === "remove",
      ignoreCertificateValidation: ignore,
    }),
    onSuccess: (c) => {
      if (c.ignoreCertificateValidation) toast.warning("Opções TLS gravadas. Validação do certificado desativada para esta câmera.");
      else toast.success("Opções TLS gravadas.");
      qc.invalidateQueries({ queryKey: ["cameras"] });
      onClose();
    },
  });

  return (
    <Dialog open={!!target} onOpenChange={(v) => !v && onClose()}>
      <DialogContent className="max-w-2xl">
        <DialogHeader>
          <DialogTitle>Certificado HTTPS — {camera?.name}</DialogTitle>
          <DialogDescription>
            A validação é sempre ativa por padrão. Cadastre o certificado da própria câmera (aceito mesmo se o IP não constar nele)
            ou da autoridade que o emitiu (exige nome/IP correto). Somente certificado público.
          </DialogDescription>
        </DialogHeader>
        <div className="space-y-4">
          {camera?.hasTrustedCertificate && mode !== "replace" ? (
            <div className="flex items-center justify-between gap-3 rounded-md border p-3 text-xs">
              <span className={mode === "remove" ? "break-all line-through" : "break-all"}>
                Cadastrado · SHA-256 <span className="font-mono">{fingerprint(camera.trustedCertificateFingerprint ?? "")}</span>
              </span>
              <div className="flex shrink-0 gap-2">
                <Button size="sm" variant="outline" onClick={() => setMode("replace")}>Substituir</Button>
                <Button size="sm" variant="outline" onClick={() => setMode(mode === "remove" ? "keep" : "remove")}>
                  {mode === "remove" ? "Manter" : "Remover"}
                </Button>
              </div>
            </div>
          ) : (
            <div className="space-y-1.5">
              <Label htmlFor="pem">Certificado confiável (PEM)</Label>
              <Textarea id="pem" rows={8} className="font-mono text-xs" placeholder="-----BEGIN CERTIFICATE-----" value={pem} onChange={(e) => setPem(e.target.value)} />
              <p className="text-xs text-muted-foreground">
                {camera?.hasTrustedCertificate ? "Vazio mantém o certificado atual." : "Vazio = só autoridades confiáveis do Windows."}
              </p>
            </div>
          )}
          <label className="flex items-start gap-2 rounded-md border border-amber-300 bg-amber-50 p-3 text-sm text-amber-900">
            <Checkbox checked={ignore} onCheckedChange={(v) => setIgnore(v === true)} className="mt-0.5" />
            <span>
              <strong>Ignorar validação do certificado desta câmera</strong> — somente para diagnóstico local. A conexão aceita
              qualquer certificado; o estado fica visível no cadastro e é registrado em log. Não afeta outras câmeras.
            </span>
          </label>
          {save.error && <ErrorAlert error={save.error} title="Não foi possível gravar" />}
        </div>
        <DialogFooter>
          <Button variant="ghost" onClick={onClose}>Cancelar</Button>
          <Button disabled={save.isPending} onClick={() => save.mutate()}>
            {save.isPending && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}Gravar
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};

/** Cadastro de câmeras, credenciais e teste de conexão. */
const Cameras = () => {
  const cameras = useQuery({ queryKey: ["cameras"], queryFn: collectorApi.cameras });
  const [creating, setCreating] = useState(false);
  const [credentialFor, setCredentialFor] = useState<Camera | null>(null);
  const [tested, setTested] = useState<{ camera: Camera; result: CameraTest } | null>(null);
  const [tlsFor, setTlsFor] = useState<{ camera: Camera; pem?: string } | null>(null);
  const test = useMutation({
    mutationFn: (c: Camera) => collectorApi.testCamera(c.id).then((result) => ({ camera: c, result })),
    onSuccess: setTested,
    onError: (e) => toast.error(e instanceof Error ? e.message : String(e)),
  });
  const qc = useQueryClient();
  const kind = useMutation({
    mutationFn: (c: Camera) => collectorApi.setCameraKind(c.id, c.kind === "Signal" ? "Camera" : "Signal"),
    onSuccess: (r) => { toast.success(r.message); qc.invalidateQueries({ queryKey: ["cameras"] }); qc.invalidateQueries({ queryKey: ["signals"] }); },
    onError: (e) => toast.error(e instanceof Error ? e.message : String(e)),
  });

  return (
    <>
      <PageHeader title="Câmeras" description="Câmeras e sinalizadores: cadastro, credenciais e teste de conexão com resultado separado por etapa."
        actions={<Button onClick={() => setCreating(true)}><Plus className="mr-1 h-4 w-4" />Novo aparelho</Button>} />
      {cameras.isLoading && <Loading />}
      {cameras.error && <ErrorAlert error={cameras.error} />}
      {cameras.data && (
        <Card>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>Nome</TableHead>
                <TableHead>Tipo</TableHead>
                <TableHead>Endereço</TableHead>
                <TableHead>Credencial</TableHead>
                <TableHead>TLS</TableHead>
                <TableHead>Última comunicação confirmada</TableHead>
                <TableHead className="text-right">Ações</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {cameras.data.length === 0 && (
                <TableRow><TableCell colSpan={7} className="py-8 text-center text-muted-foreground">Nenhum aparelho cadastrado.</TableCell></TableRow>
              )}
              {cameras.data.map((c) => (
                <TableRow key={c.id}>
                  <TableCell className="font-medium">{c.name}</TableCell>
                  <TableCell>
                    {c.kind === "Signal"
                      ? <Badge variant="secondary"><Lightbulb className="mr-1 h-3 w-3" />Sinalizador</Badge>
                      : <Badge variant="outline"><Video className="mr-1 h-3 w-3" />Câmera</Badge>}
                  </TableCell>
                  <TableCell className="font-mono text-xs">{c.host} · {c.kind === "Signal" ? "" : `RTSP ${c.rtspPort} · `}HTTPS {c.httpsPort}</TableCell>
                  <TableCell>{c.credentialUserName ?? <span className="text-amber-700">não cadastrada</span>}</TableCell>
                  <TableCell>
                    {c.ignoreCertificateValidation
                      ? <span className="inline-flex items-center gap-1 text-amber-700"><ShieldAlert className="h-4 w-4" />Validação ignorada</span>
                      : c.hasTrustedCertificate ? "Certificado cadastrado" : "Validação padrão (Windows)"}
                  </TableCell>
                  <TableCell className="whitespace-nowrap">{formatUtcBR(c.lastConfirmedContactUtc)}</TableCell>
                  <TableCell className="text-right">
                    <div className="flex justify-end gap-2">
                      <Button size="sm" variant="outline" onClick={() => setCredentialFor(c)}><KeyRound className="mr-1 h-4 w-4" />Credencial</Button>
                      <Button size="sm" variant="outline" onClick={() => setTlsFor({ camera: c })}><ShieldCheck className="mr-1 h-4 w-4" />Certificado</Button>
                      {c.kind !== "Signal" && <Button size="sm" variant="outline" asChild><Link to={`/cameras/${c.id}/eventos`}><ListTree className="mr-1 h-4 w-4" />Eventos</Link></Button>}
                      <Button size="sm" variant="outline" disabled={test.isPending} onClick={() => test.mutate(c)}>
                        {test.isPending && test.variables?.id === c.id ? <Loader2 className="mr-1 h-4 w-4 animate-spin" /> : <Stethoscope className="mr-1 h-4 w-4" />}Testar
                      </Button>
                      <Button size="sm" variant="ghost" disabled={kind.isPending} onClick={() => kind.mutate(c)}
                        title={c.kind === "Signal" ? "Volta a ser câmera de coleta" : "Marca como sinalizador: sai das listas de câmeras"}>
                        {c.kind === "Signal" ? <Video className="mr-1 h-4 w-4" /> : <Lightbulb className="mr-1 h-4 w-4" />}
                        {c.kind === "Signal" ? "Tornar câmera" : "Tornar sinalizador"}
                      </Button>
                    </div>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Card>
      )}
      <NewCameraDialog open={creating} onOpenChange={setCreating} />
      <CredentialDialog camera={credentialFor} onClose={() => setCredentialFor(null)} />
      <TestResultDialog camera={tested?.camera ?? null} result={tested?.result ?? null} onClose={() => setTested(null)}
        onTrust={(pem) => { setTlsFor({ camera: tested!.camera, pem }); setTested(null); }} />
      <TlsDialog target={tlsFor} onClose={() => setTlsFor(null)} />
    </>
  );
};

export default Cameras;
