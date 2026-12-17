import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { collectorApi } from "@/lib/collectorApi";
import type { PlateReadFilters } from "@/lib/types";

/** Chaves do cache das placas. Mudar vínculos também invalida as permanências (coluna Placa). */
export const plateKeys = {
  all: ["plates"] as const,
  links: ["plates", "links"] as const,
  areas: (cameraId: number) => ["plates", "areas", cameraId] as const,
  reads: (filters: PlateReadFilters) => ["plates", "reads", filters] as const,
};

const errorMessage = (e: unknown) => (e instanceof Error ? e.message : String(e));

/** Leituras de placa, atualizadas a cada 10 s. */
export const usePlateReads = (filters: PlateReadFilters) =>
  useQuery({ queryKey: plateKeys.reads(filters), queryFn: () => collectorApi.plateReads(filters), refetchInterval: 10_000 });

export const usePlateLinks = () => useQuery({ queryKey: plateKeys.links, queryFn: collectorApi.plateLinks });

/** Áreas do LPV já vistas nas leituras da câmera; desligado sem câmera escolhida. */
export const usePlateAreas = (cameraId: number | null) =>
  useQuery({ queryKey: plateKeys.areas(cameraId ?? 0), queryFn: () => collectorApi.plateAreas(cameraId!), enabled: cameraId !== null });

/** Ações sobre vínculos e leituras, com aviso de sucesso ou erro. */
export const usePlateActions = () => {
  const qc = useQueryClient();
  const refresh = () => {
    qc.invalidateQueries({ queryKey: plateKeys.all });
    qc.invalidateQueries({ queryKey: ["dock-stays"] });
  };
  const onError = (e: unknown) => toast.error(errorMessage(e));

  return {
    createLink: useMutation({
      mutationFn: collectorApi.createPlateLink,
      onSuccess: (l) => { toast.success(`Placas ligadas à doca ${l.dockCode}.`); refresh(); },
      onError,
    }),
    setStartCapture: useMutation({
      mutationFn: ({ id, value }: { id: number; value: boolean }) => collectorApi.setPlateLinkStartCapture(id, value),
      onSuccess: (l) => { toast.success(l.startCapture ? "Início automático da coleta ligado." : "Início automático da coleta desligado."); refresh(); },
      onError,
    }),
    endLink: useMutation({ mutationFn: collectorApi.endPlateLink, onSuccess: () => { toast.success("Vínculo encerrado."); refresh(); }, onError }),
    deleteLink: useMutation({ mutationFn: collectorApi.deletePlateLink, onSuccess: () => { toast.success("Vínculo excluído."); refresh(); }, onError }),
    backfill: useMutation({
      mutationFn: collectorApi.backfillPlates,
      onSuccess: (r) => { toast.success(`${r.created.toLocaleString("pt-BR")} leitura(s) nova(s) separada(s) dos eventos gravados.`); refresh(); },
      onError,
    }),
  };
};
