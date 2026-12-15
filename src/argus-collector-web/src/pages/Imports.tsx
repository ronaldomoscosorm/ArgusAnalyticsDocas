import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { Loader2, Upload } from "lucide-react";
import { Link } from "react-router-dom";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { ErrorAlert, PageHeader } from "@/components/common/Feedback";
import { collectorApi } from "@/lib/collectorApi";
import type { Camera } from "@/lib/types";
import { onlyCameras } from "@/lib/types";

const NONE = "__none";

const CameraSelect = ({ cameras, value, onChange }: { cameras: Camera[] | undefined; value: string; onChange: (v: string) => void }) => (
  <div className="space-y-1.5">
    <Label>Câmera de origem (opcional)</Label>
    <Select value={value} onValueChange={onChange}>
      <SelectTrigger><SelectValue /></SelectTrigger>
      <SelectContent>
        <SelectItem value={NONE}>Não informada</SelectItem>
        {cameras?.map((c) => <SelectItem key={c.id} value={String(c.id)}>{c.name}</SelectItem>)}
      </SelectContent>
    </Select>
  </div>
);

type Kind = "xml" | "configuration";

const ImportCard = ({ kind, cameras }: { kind: Kind; cameras: Camera[] | undefined }) => {
  const qc = useQueryClient();
  const [file, setFile] = useState<File | null>(null);
  const [camera, setCamera] = useState(NONE);
  const [inputKey, setInputKey] = useState(0);
  const cameraId = camera === NONE ? undefined : Number(camera);

  const run = useMutation({
    mutationFn: async (): Promise<string> => {
      if (kind === "xml") {
        const r = await collectorApi.importXml(file!, cameraId);
        if (r.alreadyImported) return "Arquivo já importado anteriormente (mesmo SHA-256); nada foi duplicado.";
        if (!r.parseSucceeded) return `Arquivo preservado, mas não interpretado: ${r.parseError}`;
        return `${r.notifications} notificação(ões) e ${r.sceneFrames} frame(s) de cena importados.`;
      }
      const r = await collectorApi.importConfiguration(file!, cameraId);
      return r.isNewVersion
        ? `Nova versão da configuração gravada${r.apiVersion ? ` (apiVersion ${r.apiVersion})` : ""}.`
        : "Configuração idêntica à última versão; nenhuma versão criada.";
    },
    onSuccess: (message) => {
      toast.success(message);
      qc.invalidateQueries({ queryKey: ["events"] });
      setFile(null);
      setInputKey((k) => k + 1);
    },
  });

  return (
    <Card>
      <CardHeader>
        <CardTitle>{kind === "xml" ? "XML do AXIS Metadata Monitor" : "JSON de configuração do Object Analytics"}</CardTitle>
        <CardDescription>
          {kind === "xml"
            ? "O arquivo é preservado íntegro. O horário de captura original fica marcado como desconhecido; o horário de recebimento é o da importação."
            : "Cada conteúdo diferente gera uma nova versão datada; versões anteriores nunca são sobrescritas."}
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-4">
        <div className="space-y-1.5">
          <Label htmlFor={`file-${kind}`}>Arquivo</Label>
          <Input key={inputKey} id={`file-${kind}`} type="file" accept={kind === "xml" ? ".xml,text/xml,application/xml" : ".json,application/json"}
            onChange={(e) => setFile(e.target.files?.[0] ?? null)} />
        </div>
        <CameraSelect cameras={cameras} value={camera} onChange={setCamera} />
        {run.error && <ErrorAlert error={run.error} title="Importação recusada" />}
        {run.data && kind === "xml" && <p className="text-sm">{run.data} <Link className="text-primary underline" to="/eventos">Consultar eventos</Link></p>}
        <Button disabled={!file || run.isPending} onClick={() => run.mutate()}>
          {run.isPending ? <Loader2 className="mr-1 h-4 w-4 animate-spin" /> : <Upload className="mr-1 h-4 w-4" />}Importar
        </Button>
      </CardContent>
    </Card>
  );
};

/** Importação de arquivos existentes para testes e análise histórica. */
const Imports = () => {
  const cameras = useQuery({ queryKey: ["cameras"], queryFn: collectorApi.cameras, select: onlyCameras });
  return (
    <>
      <PageHeader title="Importação" description="Arquivos existentes ficam identificados como importação, com nome e hash preservados." />
      <div className="grid gap-6 lg:grid-cols-2">
        <ImportCard kind="xml" cameras={cameras.data} />
        <ImportCard kind="configuration" cameras={cameras.data} />
      </div>
    </>
  );
};

export default Imports;
