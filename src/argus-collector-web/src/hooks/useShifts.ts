import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { collectorApi } from "@/lib/collectorApi";

export const shiftKeys = { all: ["shifts"] as const };

const errorMessage = (e: unknown) => (e instanceof Error ? e.message : String(e));

/** Configuração de turnos e turmas, lida do Supabase pelo coletor. */
export const useShifts = () => useQuery({ queryKey: shiftKeys.all, queryFn: () => collectorApi.shifts(14) });

/** Gravações no Supabase, com aviso de sucesso ou erro. */
export const useShiftActions = () => {
  const qc = useQueryClient();
  const refresh = () => qc.invalidateQueries({ queryKey: shiftKeys.all });
  const onError = (e: unknown) => toast.error(errorMessage(e));

  return {
    saveVersion: useMutation({
      mutationFn: collectorApi.saveShiftVersion,
      onSuccess: () => { toast.success("Configuração gravada no Supabase."); refresh(); },
      onError,
    }),
    deleteVersion: useMutation({ mutationFn: collectorApi.deleteShiftVersion, onSuccess: () => { toast.success("Configuração excluída."); refresh(); }, onError }),
    saveOverride: useMutation({ mutationFn: collectorApi.saveShiftOverride, onSuccess: () => { toast.success("Ajuste do dia gravado."); refresh(); }, onError }),
    deleteOverride: useMutation({
      mutationFn: collectorApi.deleteShiftOverride,
      onSuccess: () => { toast.success("Ajuste removido; vale a escala configurada."); refresh(); },
      onError,
    }),
  };
};
