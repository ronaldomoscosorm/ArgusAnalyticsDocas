import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { collectorApi } from "@/lib/collectorApi";

export const recordingKeys = { all: ["recording"] as const };

const errorMessage = (e: unknown) => (e instanceof Error ? e.message : String(e));

/** Sinal de gravação das docas, atualizado a cada 5 s. */
export const useRecording = () => useQuery({ queryKey: recordingKeys.all, queryFn: collectorApi.recording, refetchInterval: 5_000 });

export const useRecordingActions = () => {
  const qc = useQueryClient();
  const set = (data: unknown) => qc.setQueryData(recordingKeys.all, data);
  const onError = (e: unknown) => toast.error(errorMessage(e));
  return {
    save: useMutation({
      mutationFn: collectorApi.updateRecording,
      onSuccess: (r, v) => { set(r); toast.success(v.enabled ? `Sinal de gravação da doca ${v.dockCode} salvo.` : `Sinal de gravação da doca ${v.dockCode} desligado.`); },
      onError,
    }),
    remove: useMutation({ mutationFn: collectorApi.removeRecording, onSuccess: (r) => { set(r); toast.success("Sinal de gravação removido."); }, onError }),
    test: useMutation({
      mutationFn: collectorApi.testRecording,
      onSuccess: (r) => { set(r); toast.success(`Entrada ligada por ${r.testSeconds} s. Confira no AXIS Camera Station se a gravação começou.`); },
      onError,
    }),
  };
};
