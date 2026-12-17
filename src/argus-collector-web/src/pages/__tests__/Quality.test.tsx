import { beforeEach, describe, expect, it, vi } from "vitest";
import { render, screen } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactNode } from "react";
import Quality from "@/pages/Quality";
import { collectorApi } from "@/lib/collectorApi";

vi.mock("@/lib/collectorApi", () => ({ collectorApi: { quality: vi.fn() } }));
const api = vi.mocked(collectorApi);
const wrapper = ({ children }: { children: ReactNode }) => (
  <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{children}</QueryClientProvider>
);

beforeEach(() => {
  vi.clearAllMocks();
  api.quality.mockResolvedValue({
    fromUtc: "2026-12-16T12:00:00Z", toUtc: "2026-12-17T12:00:00Z", gapToleranceSeconds: 60, minimumDurationSeconds: 60, severity: "Alert",
    docks: [{
      cameraId: 1, dockCode: "D01", stays: 3, occupiedSeconds: 7200, drops: 498, dropsPerHour: 249, longestDropSeconds: 57, zeroSecondsInStays: 1600,
      overCountSeconds: 300, maxCount: 4, shortOccupancies: 2, interrupted: 0,
      splits: [{ endUtc: "2026-12-17T04:54:10Z", nextStartUtc: "2026-12-17T04:55:49Z", gapSeconds: 99 }], countSamples: 900,
      lastDataUtc: "2026-12-17T11:59:00Z", severity: "Alert",
      findings: [
        { code: "split", severity: "Alert", message: "1 permanência recomeçou menos de 180 s depois da anterior (menor intervalo: 99 s).", suggestion: "Confira a gravação nesses horários." },
        { code: "near-limit", severity: "Warning", message: "A câmera ficou 57 s sem ver o veículo parado, perto do limite de 60 s.", suggestion: "Avalie a tolerância." },
      ],
    }],
  });
});

describe("Qualidade da detecção", () => {
  it("mostra as medidas e os achados de cada doca", async () => {
    render(<Quality />, { wrapper });
    expect(await screen.findByText("Doca D01")).toBeInTheDocument();
    expect(screen.getByText("alerta")).toBeInTheDocument();
    expect(screen.getByText("57 s")).toBeInTheDocument();
    expect(screen.getByText(/recomeçou menos de 180 s/)).toBeInTheDocument();
    expect(screen.getByText(/17\/12\/2026 01:54:10 \(99 s vazia\)/)).toBeInTheDocument();
    expect(api.quality).toHaveBeenCalledWith({});
  });
});
