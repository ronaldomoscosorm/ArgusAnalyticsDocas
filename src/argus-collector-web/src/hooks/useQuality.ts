import { useQuery } from "@tanstack/react-query";
import { collectorApi } from "@/lib/collectorApi";
import type { QualityFilters } from "@/lib/types";

/** Checagens de qualidade da detecção, refeitas a cada minuto. */
export const useDetectionQuality = (filters: QualityFilters) =>
  useQuery({ queryKey: ["quality", filters], queryFn: () => collectorApi.quality(filters), refetchInterval: 60_000 });
