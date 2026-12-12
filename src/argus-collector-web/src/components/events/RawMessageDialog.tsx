import { useQuery } from "@tanstack/react-query";
import { Download } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { ErrorAlert, Loading } from "@/components/common/Feedback";
import { collectorApi } from "@/lib/collectorApi";
import { formatBytes } from "@/lib/dateBR";

const PREVIEW_CHARS = 200_000;

/** Exibe a mensagem original como recebida. Arquivos importados grandes são truncados na tela, nunca no download. */
export const RawMessageDialog = ({ rawMessageId, onClose }: { rawMessageId: number | null; onClose: () => void }) => {
  const raw = useQuery({
    queryKey: ["raw", rawMessageId],
    enabled: rawMessageId !== null,
    staleTime: Infinity,
    queryFn: async () => {
      const res = await fetch(collectorApi.rawUrl(rawMessageId!));
      if (!res.ok) throw new Error(`Mensagem não encontrada (HTTP ${res.status}).`);
      const buffer = await res.arrayBuffer();
      return {
        text: new TextDecoder().decode(buffer),
        bytes: buffer.byteLength,
        sha256: res.headers.get("x-payload-sha256"),
        parse: res.headers.get("x-parse-status"),
      };
    },
  });

  return (
    <Dialog open={rawMessageId !== null} onOpenChange={(v) => !v && onClose()}>
      <DialogContent className="max-w-5xl">
        <DialogHeader>
          <DialogTitle>Mensagem original {rawMessageId}</DialogTitle>
          <DialogDescription className="break-all font-mono text-xs">
            {raw.data ? `${formatBytes(raw.data.bytes)} · parsing ${raw.data.parse} · SHA-256 ${raw.data.sha256}` : " "}
          </DialogDescription>
        </DialogHeader>
        {raw.isLoading && <Loading />}
        {raw.error && <ErrorAlert error={raw.error} />}
        {raw.data && (
          <>
            {raw.data.text.length > PREVIEW_CHARS && (
              <p className="text-xs text-amber-700">Exibindo os primeiros {PREVIEW_CHARS.toLocaleString("pt-BR")} caracteres. Baixe o arquivo para ver o conteúdo integral.</p>
            )}
            <pre className="max-h-[60vh] overflow-auto whitespace-pre-wrap break-all rounded-md bg-muted p-3 font-mono text-xs">
              {raw.data.text.slice(0, PREVIEW_CHARS)}
            </pre>
            <div className="flex justify-end">
              <Button variant="outline" asChild>
                <a href={collectorApi.rawUrl(rawMessageId!)} download><Download className="mr-1 h-4 w-4" />Baixar original</a>
              </Button>
            </div>
          </>
        )}
      </DialogContent>
    </Dialog>
  );
};
