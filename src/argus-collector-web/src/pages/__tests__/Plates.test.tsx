import { describe, expect, it, vi, beforeEach } from "vitest";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactNode } from "react";
import Plates from "@/pages/Plates";
import { collectorApi } from "@/lib/collectorApi";

vi.mock("@/lib/collectorApi", () => ({
  collectorApi: {
    cameras: vi.fn(),
    docks: vi.fn(),
    plateLinks: vi.fn(),
    plateAreas: vi.fn(),
    plateReads: vi.fn(),
    createPlateLink: vi.fn(),
    setPlateLinkStartCapture: vi.fn(),
    endPlateLink: vi.fn(),
    deletePlateLink: vi.fn(),
    backfillPlates: vi.fn(),
  },
}));

const api = vi.mocked(collectorApi);

const wrapper = ({ children }: { children: ReactNode }) => (
  <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{children}</QueryClientProvider>
);

beforeEach(() => {
  vi.clearAllMocks();
  api.cameras.mockResolvedValue([
    { id: 9, name: "Portaria LPV", kind: "Camera" },
    { id: 5, name: "Sinalizador D01", kind: "Signal" },
  ] as never);
  api.docks.mockResolvedValue([{ dockCode: "D01", enabled: true, activeMappings: 1, scenarios: ["1"], updatedAtUtc: null }]);
  api.plateLinks.mockResolvedValue([
    { id: 3, cameraId: 9, area: null, dockCode: "D01", startCapture: true, validFromUtc: "2026-12-16T12:00:00Z", validToUtc: null, active: true },
  ]);
  api.plateAreas.mockResolvedValue([]);
  api.plateReads.mockResolvedValue({
    total: 2,
    reads: [
      { id: 2, cameraId: 9, cameraName: "Portaria LPV", timeUtc: "2026-12-16T15:01:00Z", plate: "ABC1D23", eventType: "New", country: "BRA", region: null,
        area: "1", direction: "in", listName: "allowlist", confidence: 0.87, vehicleId: "42", dockCode: "D01", topic: null },
      { id: 1, cameraId: 9, cameraName: "Portaria LPV", timeUtc: "2026-12-16T15:00:00Z", plate: "QWE4R56", eventType: null, country: null, region: null,
        area: null, direction: null, listName: null, confidence: null, vehicleId: null, dockCode: null, topic: null },
    ],
  });
  api.deletePlateLink.mockResolvedValue({ id: 3 });
});

describe("Placas", () => {
  it("mostra as leituras ligadas à doca e as avulsas, no horário de Brasília", async () => {
    render(<Plates />, { wrapper });
    expect(await screen.findByText(/^ABC1D23/)).toHaveTextContent("ABC1D23BRA");
    expect(screen.getByText("QWE4R56")).toBeInTheDocument();
    expect(screen.getByText("avulsa")).toBeInTheDocument();
    expect(screen.getByText("16/12/2026 12:01:00")).toBeInTheDocument();
    expect(screen.getByText("0,87")).toBeInTheDocument();
    expect(screen.getByText(/2 leitura\(s\)/)).toBeInTheDocument();
  });

  it("valida o vínculo antes de enviar", async () => {
    render(<Plates />, { wrapper });
    fireEvent.click(await screen.findByRole("button", { name: /Ligar à doca/ }));
    expect(await screen.findByText("Escolha a câmera com o LPV.")).toBeInTheDocument();
    expect(screen.getByText("Escolha a doca.")).toBeInTheDocument();
    expect(api.createPlateLink).not.toHaveBeenCalled();
  });

  it("pede confirmação antes de excluir um vínculo", async () => {
    render(<Plates />, { wrapper });
    fireEvent.click(await screen.findByRole("button", { name: "Excluir o vínculo da doca D01" }));
    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).getByText(/voltam a ser avulsas/)).toBeInTheDocument();
    expect(api.deletePlateLink).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole("button", { name: "Excluir" }));
    await waitFor(() => expect(api.deletePlateLink).toHaveBeenCalled());
    expect(api.deletePlateLink.mock.calls[0][0]).toBe(3);
  });
});
