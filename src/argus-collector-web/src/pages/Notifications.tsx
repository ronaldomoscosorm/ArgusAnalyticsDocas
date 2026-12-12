import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { Loader2, Send, Trash2 } from "lucide-react";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ErrorAlert, Loading, PageHeader } from "@/components/common/Feedback";
import { collectorApi } from "@/lib/collectorApi";
import { formatDuration, formatUtcBR } from "@/lib/dateBR";
import type { NotificationChannel, NotificationStatus } from "@/lib/types";

const GENERAL = "__geral__";

const LEVEL_CLASS: Record<string, string> = {
  Livre: "bg-green-600 text-white hover:bg-green-600",
  Amarelo: "bg-yellow-300 text-yellow-950 hover:bg-yellow-300",
  Laranja: "bg-orange-500 text-white hover:bg-orange-500",
  Vermelho: "bg-red-600 text-white hover:bg-red-600",
  Roxo: "bg-purple-700 text-white hover:bg-purple-700",
};

const STATUS: Record<NotificationStatus, { label: string; variant: "default" | "secondary" | "destructive" | "outline" }> = {
  Sent: { label: "enviado", variant: "default" },
  Pending: { label: "aguardando nova tentativa", variant: "secondary" },
  Failed: { label: "falhou", variant: "destructive" },
  NoRecipients: { label: "sem destinatários", variant: "outline" },
};

const ChannelCard = ({ channel }: { channel: NotificationChannel }) => {
  const qc = useQueryClient();
  const [enabled, setEnabled] = useState(channel.enabled);
  const [sender, setSender] = useState(channel.senderAddress);
  const [secret, setSecret] = useState("");
  const [testTo, setTestTo] = useState("");

  const save = useMutation({
    mutationFn: (remove: boolean) => collectorApi.updateNotificationChannel({
      enabled: remove ? false : enabled, senderAddress: sender.trim(), connectionString: secret.trim() || undefined, removeConnectionString: remove,
    }),
    onSuccess: (c) => {
      toast.success(c.enabled ? "Alertas ativados." : "Configuração salva.");
      setSecret("");
      setEnabled(c.enabled);
      qc.invalidateQueries({ queryKey: ["notifications"] });
    },
  });
  const test = useMutation({
    mutationFn: () => collectorApi.sendTestEmail(testTo.trim()),
    onSuccess: () => toast.success(`E-mail de teste aceito pelo serviço para ${testTo.trim()}.`),
  });

  return (
    <Card>
      <CardHeader>
        <CardTitle className="text-base">Envio (Azure Communication Services)</CardTitle>
        <CardDescription>
          Um e-mail a cada entrada em Amarelo, Laranja, Vermelho e Roxo e quando a doca é liberada, pela permanência calculada pelo coletor.
          Só trocas a partir da ativação geram e-mail.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-4">
        <div className="grid gap-4 md:grid-cols-2">
          <div className="space-y-1.5">
            <Label htmlFor="sender">Remetente</Label>
            <Input id="sender" placeholder="DoNotReply@empresa.com.br" value={sender} onChange={(e) => setSender(e.target.value)} />
            <p className="text-xs text-muted-foreground">Deve estar verificado no recurso do Azure Communication Services.</p>
          </div>
          <div className="space-y-1.5">
            <Label htmlFor="secret">Connection string</Label>
            <Input id="secret" type="password" autoComplete="off" placeholder={channel.hasConnectionString ? "•••••• gravada — preencha só para trocar" : "endpoint=https://…;accesskey=…"}
              value={secret} onChange={(e) => setSecret(e.target.value)} />
            <p className="text-xs text-muted-foreground">
              {channel.hasConnectionString ? `Gravada cifrada (endpoint ${channel.endpointHost}). Nunca é exibida.` : "Não cadastrada."}
            </p>
          </div>
        </div>
        <label className="flex items-start gap-2 text-sm">
          <Checkbox checked={enabled} onCheckedChange={(v) => setEnabled(v === true)} className="mt-0.5" />
          <span>Enviar alertas de troca de faixa{channel.enabled && channel.enabledSinceUtc ? ` (ativos desde ${formatUtcBR(channel.enabledSinceUtc)})` : ""}</span>
        </label>
        {save.error && <ErrorAlert error={save.error} title="Configuração não salva" />}
        <div className="flex flex-wrap gap-2">
          <Button disabled={save.isPending} onClick={() => save.mutate(false)}>
            {save.isPending && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}Salvar
          </Button>
          {channel.hasConnectionString && <Button variant="ghost" className="text-destructive" disabled={save.isPending} onClick={() => save.mutate(true)}>Apagar connection string</Button>}
        </div>

        <div className="flex flex-wrap items-end gap-2 border-t pt-4">
          <div className="space-y-1.5">
            <Label htmlFor="testTo">Enviar e-mail de teste para</Label>
            <Input id="testTo" className="w-72" placeholder="voce@empresa.com.br" value={testTo} onChange={(e) => setTestTo(e.target.value)} />
          </div>
          <Button variant="outline" disabled={!testTo.trim() || test.isPending || !channel.hasConnectionString} onClick={() => test.mutate()}>
            {test.isPending ? <Loader2 className="mr-1 h-4 w-4 animate-spin" /> : <Send className="mr-1 h-4 w-4" />}Testar
          </Button>
        </div>
        {test.error && <ErrorAlert error={test.error} title="Teste não enviado" />}
      </CardContent>
    </Card>
  );
};

/** Configuração dos alertas por e-mail, destinatários por doca e histórico de envios. */
const Notifications = () => {
  const qc = useQueryClient();
  const channel = useQuery({ queryKey: ["notifications", "channel"], queryFn: collectorApi.notificationChannel });
  const recipients = useQuery({ queryKey: ["notifications", "recipients"], queryFn: collectorApi.notificationRecipients });
  const history = useQuery({ queryKey: ["notifications", "history"], queryFn: collectorApi.notifications, refetchInterval: 15000 });
  const mappings = useQuery({ queryKey: ["docks", "mappings", "all"], queryFn: () => collectorApi.dockMappings() });
  const [dock, setDock] = useState(GENERAL);
  const [address, setAddress] = useState("");

  const add = useMutation({
    mutationFn: () => collectorApi.addNotificationRecipient({ dockCode: dock === GENERAL ? undefined : dock, address: address.trim() }),
    onSuccess: () => { setAddress(""); qc.invalidateQueries({ queryKey: ["notifications", "recipients"] }); },
  });
  const remove = useMutation({
    mutationFn: (id: number) => collectorApi.deleteNotificationRecipient(id),
    onSuccess: () => qc.invalidateQueries({ queryKey: ["notifications", "recipients"] }),
  });

  if (channel.isLoading || recipients.isLoading) return <Loading />;
  if (channel.error || recipients.error) return <ErrorAlert error={channel.error ?? recipients.error} />;

  const docks = [...new Set((mappings.data ?? []).map((m) => m.dockCode))].sort();
  const groups = [null, ...docks.filter((d) => recipients.data?.some((r) => r.dockCode === d)),
    ...[...new Set(recipients.data?.map((r) => r.dockCode).filter((d): d is string => !!d && !docks.includes(d)))]];

  return (
    <>
      <PageHeader title="Notificações" description="Alertas por e-mail a cada troca de faixa das docas." />
      <div className="space-y-6">
        <ChannelCard key={channel.data?.updatedAtUtc ?? "novo"} channel={channel.data!} />

        <Card>
          <CardHeader>
            <CardTitle className="text-base">Destinatários</CardTitle>
            <CardDescription>Cada doca usa a própria lista; docas sem lista própria usam a lista geral.</CardDescription>
          </CardHeader>
          <CardContent className="space-y-4">
            <div className="flex flex-wrap items-end gap-2">
              <div className="space-y-1.5">
                <Label>Lista</Label>
                <Select value={dock} onValueChange={setDock}>
                  <SelectTrigger className="w-44"><SelectValue /></SelectTrigger>
                  <SelectContent>
                    <SelectItem value={GENERAL}>Geral</SelectItem>
                    {docks.map((d) => <SelectItem key={d} value={d}>{d}</SelectItem>)}
                  </SelectContent>
                </Select>
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="address">E-mail</Label>
                <Input id="address" className="w-72" placeholder="operacao@empresa.com.br" value={address} onChange={(e) => setAddress(e.target.value)}
                  onKeyDown={(e) => e.key === "Enter" && address.trim() && add.mutate()} />
              </div>
              <Button variant="outline" disabled={!address.trim() || add.isPending} onClick={() => add.mutate()}>Adicionar</Button>
            </div>
            {add.error && <ErrorAlert error={add.error} title="Destinatário não adicionado" />}
            {docks.length === 0 && <p className="text-sm text-muted-foreground">Nenhuma doca vinculada ainda; cadastre em Docas para criar listas por doca.</p>}
            <Table>
              <TableHeader>
                <TableRow><TableHead className="w-40">Lista</TableHead><TableHead>Destinatários</TableHead></TableRow>
              </TableHeader>
              <TableBody>
                {groups.map((g) => {
                  const list = recipients.data?.filter((r) => r.dockCode === g) ?? [];
                  return (
                    <TableRow key={g ?? GENERAL}>
                      <TableCell className="font-medium">{g ?? "Geral"}</TableCell>
                      <TableCell>
                        {list.length === 0
                          ? <span className="text-sm text-muted-foreground">{g === null ? "vazia — docas sem lista própria não recebem alertas" : "—"}</span>
                          : <div className="flex flex-wrap gap-2">{list.map((r) => (
                              <Badge key={r.id} variant="secondary" className="gap-1 pr-1">
                                {r.address}
                                <button type="button" aria-label={`Remover ${r.address}`} className="rounded p-0.5 hover:bg-muted" onClick={() => remove.mutate(r.id)}>
                                  <Trash2 className="h-3 w-3" />
                                </button>
                              </Badge>
                            ))}</div>}
                      </TableCell>
                    </TableRow>
                  );
                })}
              </TableBody>
            </Table>
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle className="text-base">Histórico de alertas</CardTitle>
            <CardDescription>Últimos 200, atualizado a cada 15 s. Falhas são tentadas de novo até 5 vezes.</CardDescription>
          </CardHeader>
          <CardContent>
            {history.error && <ErrorAlert error={history.error} />}
            {!history.data?.length && !history.error && (
              <Alert><AlertDescription>Nenhum alerta ainda.</AlertDescription></Alert>
            )}
            {!!history.data?.length && (
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>Troca</TableHead>
                    <TableHead>Doca</TableHead>
                    <TableHead>Faixa</TableHead>
                    <TableHead>Chegada</TableHead>
                    <TableHead className="text-right">Tempo</TableHead>
                    <TableHead>Envio</TableHead>
                    <TableHead>Destinatários</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {history.data.map((n) => (
                    <TableRow key={n.id}>
                      <TableCell className="whitespace-nowrap">{formatUtcBR(n.triggeredAtUtc)}</TableCell>
                      <TableCell className="font-medium">{n.dockCode}</TableCell>
                      <TableCell>
                        <Badge className={LEVEL_CLASS[n.level]}>{n.level === "Livre" ? "Liberada" : n.level}</Badge>
                        {n.reachedLevel && <span className="ml-1 text-xs text-muted-foreground">máx. {n.reachedLevel}</span>}
                      </TableCell>
                      <TableCell className="whitespace-nowrap">{formatUtcBR(n.stayStartUtc)}</TableCell>
                      <TableCell className="text-right tabular-nums">{formatDuration(n.durationSeconds)}</TableCell>
                      <TableCell>
                        <Badge variant={STATUS[n.status].variant}>{STATUS[n.status].label}</Badge>
                        {n.lastError && <span className="block max-w-xs text-xs text-destructive">{n.lastError}</span>}
                      </TableCell>
                      <TableCell className="text-xs">{n.recipients ?? "—"}</TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            )}
          </CardContent>
        </Card>
      </div>
    </>
  );
};

export default Notifications;
