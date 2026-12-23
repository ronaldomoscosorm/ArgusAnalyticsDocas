import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { collectorApi } from "@/lib/collectorApi";
import type { StayPhotoFilters } from "@/lib/types";

export const photoKeys = {
  all: ["photos"] as const,
  stays: (filters: StayPhotoFilters) => ["photos", "stays", filters] as const,
};

const errorMessage = (e: unknown) => (e instanceof Error ? e.message : String(e));

/** Configuração e situação das fotos por doca, atualizada a cada 10 s. */
export const usePhotos = () => useQuery({ queryKey: photoKeys.all, queryFn: collectorApi.photos, refetchInterval: 10_000 });

/** Permanências com fotos, atualizadas a cada 30 s. */
export const useStayPhotos = (filters: StayPhotoFilters) =>
  useQuery({ queryKey: photoKeys.stays(filters), queryFn: () => collectorApi.stayPhotos(filters), refetchInterval: 30_000, placeholderData: keepPreviousData });

export const usePhotoActions = () => {
  const qc = useQueryClient();
  const set = (data: unknown) => qc.setQueryData(photoKeys.all, data);
  const onError = (e: unknown) => toast.error(errorMessage(e));
  return {
    save: useMutation({
      mutationFn: collectorApi.updatePhotos,
      onSuccess: (r, v) => { set(r); toast.success(v.enabled ? `Fotos da doca ${v.dockCode} ligadas.` : `Fotos da doca ${v.dockCode} desligadas.`); },
      onError,
    }),
    remove: useMutation({
      mutationFn: collectorApi.removePhotos,
      onSuccess: (r) => { set(r); toast.success("Configuração das fotos removida. As fotos guardadas ficam até o prazo."); },
      onError,
    }),
    saveAiKey: useMutation({
      mutationFn: collectorApi.setPhotoAiKey,
      onSuccess: (r) => { set(r); toast.success("Chave conferida e gravada. Ligue a consulta em cada doca, em Configurar."); },
      onError,
    }),
    removeAiKey: useMutation({
      mutationFn: collectorApi.removePhotoAiKey,
      onSuccess: (r) => { set(r); toast.success("Chave removida. A consulta ao Claude foi desligada em todas as docas."); },
      onError,
    }),
    test: useMutation({ mutationFn: collectorApi.testPhoto, onError }),
    decide: useMutation({
      mutationFn: collectorApi.decideStay,
      onSuccess: (r) => {
        qc.invalidateQueries({ queryKey: ["photos", "stays"] });
        if (r.decisionPending) toast.warning(r.decisionError ?? "Decisão guardada; será enviada ao Supabase quando houver conexão.");
        else toast.success(r.decision === "None" ? "Decisão desfeita." : "Decisão aplicada. O painel já mostra o novo tempo.");
      },
      onError,
    }),
    decideSwap: useMutation({
      mutationFn: collectorApi.decideSwap,
      onSuccess: (r, v) => {
        qc.invalidateQueries({ queryKey: ["photos", "stays"] });
        const swap = r.swaps.find((s) => s.id === v.swapId);
        if (swap?.pending) toast.warning(swap.error ?? "Decisão guardada; será enviada ao Supabase quando houver conexão.");
        else toast.success(v.action === "Split" ? "Tempos separados. O painel já mostra os dois caminhões." : v.action === "Undo" ? "Decisão desfeita." : "Mantida como um só caminhão.");
      },
      onError,
    }),
  };
};
