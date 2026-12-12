import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { Loader2, PlugZap, RefreshCw } from "lucide-react";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { ErrorAlert, Loading, PageHeader } from "@/components/common/Feedback";
import { collectorApi } from "@/lib/collectorApi";
import { formatUtcBR } from "@/lib/dateBR";
import type { ReplicationStatus } from "@/lib/types";

const number = new Intl.NumberFormat("pt-BR");

const ConfigCard = ({ status }: { status: ReplicationStatus }) => {
  const qc = useQueryClient();
  const [enabled, setEnabled] = useState(status.enabled);
  const [secret, setSecret] = useState("");
  const [pem, setPem] = useState("");

  const refresh = () => qc.invalidateQueries({ queryKey: ["replication"] });
  const save = useMutation({
    mutationFn: (opts: { remove?: boolean; removeCertificate?: boolean }) => collectorApi.updateReplication({
      enabled: opts.remove ? false : enabled,
      connectionString: secret.trim() || undefined,
      rootCertificatePem: opts.removeCertificate ? "" : pem.trim() || undefined,
      removeConnectionString: opts.remove,
    }),
    onSuccess: (s) => { toast.success(s.enabled ? "Réplica ativada." : "Configuração salva."); setSecret(""); setPem(""); refresh(); },
  });
  const test = useMutation({ mutationFn: collectorApi.testReplication, onSuccess: (r) => { toast.success(r.message); refresh(); } });

  return (
    <Card>
      <CardHeader>
        <CardTitle className="text-base">Conexão</CardTitle>
        <CardDescription>
          No Supabase: <strong>Connect → Session pooler</strong>, copie a URI e troque [YOUR-PASSWORD] pela senha do banco.
          O pooler funciona em IPv4; a conexão direta (db.…supabase.co) exige IPv6.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-4">
        <div className="space-y-1.5">
          <Label htmlFor="pg">Connection string do Postgres</Label>
          <Input id="pg" type="password" autoComplete="off" value={secret} onChange={(e) => setSecret(e.target.value)}
            placeholder={status.hasConnectionString ? "•••••• gravada — preencha só para trocar" : "postgresql://postgres.<projeto>:<senha>@aws-0-<região>.pooler.supabase.com:5432/postgres"} />
          <p className="text-xs text-muted-foreground">
            {status.hasConnectionString ? `Gravada cifrada: ${status.target}. A senha nunca é exibida.` : "Não cadastrada."}
          </p>
        </div>
        <div className="space-y-1.5">
          <Label htmlFor="pem">Certificado raiz (opcional)</Label>
          <Textarea id="pem" rows={3} className="font-mono text-xs" value={pem} onChange={(e) => setPem(e.target.value)}
            placeholder={status.hasRootCertificate ? "Certificado gravado — cole outro só para trocar" : "-----BEGIN CERTIFICATE-----"} />
          <p className="text-xs text-muted-foreground">
            O servidor é sempre validado. Se o teste acusar certificado, baixe-o no Supabase (Database → Settings → SSL Configuration) e cole aqui.
          </p>
        </div>
        <label className="flex items-start gap-2 text-sm">
          <Checkbox checked={enabled} onCheckedChange={(v) => setEnabled(v === true)} className="mt-0.5" />
          <span>Enviar os dados ao Supabase a cada 30 s</span>
        </label>
        {save.error && <ErrorAlert error={save.error} title="Configuração não salva" />}
        {test.error && <ErrorAlert error={test.error} title="Conexão falhou" />}
        <div className="flex flex-wrap gap-2">
          <Button disabled={save.isPending} onClick={() => save.mutate({})}>
            {save.isPending && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}Salvar
          </Button>
          <Button variant="outline" disabled={!status.hasConnectionString || test.isPending} onClick={() => test.mutate()}>
            {test.isPending ? <Loader2 className="mr-1 h-4 w-4 animate-spin" /> : <PlugZap className="mr-1 h-4 w-4" />}Testar e criar estrutura
          </Button>
          {status.hasRootCertificate && <Button variant="ghost" disabled={save.isPending} onClick={() => save.mutate({ removeCertificate: true })}>Remover certificado</Button>}
          {status.hasConnectionString && <Button variant="ghost" className="text-destructive" disabled={save.isPending} onClick={() => save.mutate({ remove: true })}>Apagar connection string</Button>}
        </div>
      </CardContent>
    </Card>
  );
};

/** Réplica dos dados do coletor no Postgres do Supabase. */
const Replication = () => {
  const qc = useQueryClient();
  const status = useQuery({ queryKey: ["replication"], queryFn: collectorApi.replication, refetchInterval: 10000 });
  const run = useMutation({
    mutationFn: collectorApi.runReplication,
    onSuccess: (r) => { toast.success(r.message); qc.invalidateQueries({ queryKey: ["replication"] }); },
  });

  if (status.isLoading) return <Loading />;
  if (status.error || !status.data) return <ErrorAlert error={status.error} />;
  const s = status.data;

  return (
    <>
      <PageHeader title="Supabase" description="Cópia dos dados no Postgres do Supabase. O banco local continua sendo o principal: sem internet, nada se perde." />
      <div className="space-y-6">
        <Card>
          <CardHeader className="flex flex-row items-start justify-between space-y-0">
            <div>
              <CardTitle className="text-base">Situação</CardTitle>
              <CardDescription>Esquema <code>argus</code>: câmeras, vínculos de doca, sessões, eventos com itens, permanências e alertas. O XML bruto não é enviado.</CardDescription>
            </div>
            <Badge variant={s.enabled ? (s.lastError ? "destructive" : "default") : "outline"}>
              {s.enabled ? (s.lastError ? "com falha" : "ativa") : "desativada"}
            </Badge>
          </CardHeader>
          <CardContent className="space-y-4">
            <dl className="grid gap-4 text-sm sm:grid-cols-4">
              <div><dt className="text-muted-foreground">Eventos enviados</dt><dd className="text-lg font-semibold tabular-nums">{number.format(s.eventsReplicated)}</dd></div>
              <div><dt className="text-muted-foreground">Pendentes</dt><dd className="text-lg font-semibold tabular-nums">{number.format(s.pendingEvents)}</dd></div>
              <div><dt className="text-muted-foreground">Último envio</dt><dd>{s.lastSuccessUtc ? formatUtcBR(s.lastSuccessUtc) : "—"}</dd></div>
              <div><dt className="text-muted-foreground">Última tentativa</dt><dd>{s.lastAttemptUtc ? formatUtcBR(s.lastAttemptUtc) : "—"}</dd></div>
            </dl>
            {s.lastError && (
              <Alert variant="destructive">
                <AlertTitle>Último envio falhou — os dados seguem pendentes</AlertTitle>
                <AlertDescription>{s.lastError}</AlertDescription>
              </Alert>
            )}
            {run.error && <ErrorAlert error={run.error} />}
            <Button variant="outline" disabled={!s.enabled || run.isPending} onClick={() => run.mutate()}>
              {run.isPending ? <Loader2 className="mr-1 h-4 w-4 animate-spin" /> : <RefreshCw className="mr-1 h-4 w-4" />}Enviar agora
            </Button>
          </CardContent>
        </Card>
        <ConfigCard key={s.updatedAtUtc ?? "novo"} status={s} />
      </div>
    </>
  );
};

export default Replication;
