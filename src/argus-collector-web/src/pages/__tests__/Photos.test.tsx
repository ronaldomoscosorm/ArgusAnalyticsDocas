import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactNode } from "react";
import Photos from "@/pages/Photos";
import { collectorApi } from "@/lib/collectorApi";
import type { PhotoOverview, StayPhotoPage } from "@/lib/types";

vi.mock("@/lib/collectorApi", () => ({
  collectorApi: {
    photos: vi.fn(), updatePhotos: vi.fn(), removePhotos: vi.fn(), testPhoto: vi.fn(), stayPhotos: vi.fn(),
    photoUrl: (id: number) => `http://coletor/api/photos/${id}`,
  },
}));
vi.mock("sonner", () => ({ toast: { success: vi.fn(), error: vi.fn() } }));
const api = vi.mocked(collectorApi);
const wrapper = ({ children }: { children: ReactNode }) => (
  <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{children}</QueryClientProvider>
);

const overview: PhotoOverview = {
  captureIntervalSeconds: 60, retentionDays: 30, storedPhotos: 6, storedBytes: 1_200_000,
  cameras: [{ cameraId: 1, name: "Doca 5", host: "172.16.0.222" }],
  docks: [
    { dockCode: "D05", situation: "Amarelo", occupied: true, options: { cameraId: 1, enabled: true }, cameraName: "Doca 5", state: "Capturing",
      currentStayStartUtc: "2026-12-21T12:30:00Z", currentPhotos: 4, lastCaptureUtc: "2026-12-21T12:33:00Z", lastError: null, nextAttemptUtc: null },
    { dockCode: "D06", situation: "Livre", occupied: false, options: null, cameraName: null, state: "Disabled",
      currentStayStartUtc: null, currentPhotos: 0, lastCaptureUtc: null, lastError: null, nextAttemptUtc: null },
  ],
};

const stays: StayPhotoPage = {
  total: 1, page: 1, pageSize: 10,
  items: [{
    id: 7, dockCode: "D05", stayStartUtc: "2026-12-21T10:45:35Z", stayEndUtc: "2026-12-21T12:47:29Z", durationSeconds: 7313, level: "Roxo",
    suspect: true, reasons: ["09:30:10 · vaga vazia por 59 s, 3 quedas"], finalized: true,
    photos: [
      { id: 1, kind: "Entry", capturedAtUtc: "2026-12-21T10:46:05Z", note: "Entrada", bytes: 200000 },
      { id: 2, kind: "Suspect", capturedAtUtc: "2026-12-21T12:30:00Z", note: "Antes: 09:30:10 · vaga vazia por 59 s, 3 quedas", bytes: 200000 },
      { id: 3, kind: "Suspect", capturedAtUtc: "2026-12-21T12:32:00Z", note: "Depois: 09:30:10 · vaga vazia por 59 s, 3 quedas", bytes: 200000 },
      { id: 4, kind: "Exit", capturedAtUtc: "2026-12-21T12:47:00Z", note: "Saída", bytes: 200000 },
    ],
  }],
};

beforeEach(() => {
  vi.clearAllMocks();
  // O jsdom não tem os endereços locais de arquivos (blob:).
  URL.revokeObjectURL = vi.fn();
  api.photos.mockResolvedValue(overview);
  api.updatePhotos.mockResolvedValue(overview);
  api.stayPhotos.mockResolvedValue(stays);
});

describe("Fotos", () => {
  it("mostra a situação das fotos de cada doca", async () => {
    render(<Photos />, { wrapper });
    const d05 = (await screen.findAllByText("D05")).map((e) => e.closest("tr")).find(Boolean) as HTMLElement;
    expect(within(d05).getByText("tirando fotos")).toBeInTheDocument();
    expect(within(d05).getByText(/4 foto\(s\)/)).toBeInTheDocument();
    const d06 = screen.getByText("D06").closest("tr") as HTMLElement;
    expect(within(d06).getByText("não configurado")).toBeInTheDocument();
    expect(within(d06).queryByRole("button", { name: /Testar/ })).not.toBeInTheDocument();
    expect(screen.getByText(/uma foto a cada 60 s/)).toBeInTheDocument();
  });

  it("lista a permanência com possível troca e as fotos de antes e depois", async () => {
    render(<Photos />, { wrapper });
    expect(await screen.findByText("Possível troca")).toBeInTheDocument();
    expect(screen.getByText("09:30:10 · vaga vazia por 59 s, 3 quedas")).toBeInTheDocument();
    const images = screen.getAllByRole("img");
    expect(images.map((i) => i.getAttribute("src"))).toEqual([1, 2, 3, 4].map((id) => `http://coletor/api/photos/${id}`));
    fireEvent.click(screen.getByRole("button", { name: /Abrir foto: Saída/ }));
    expect(await screen.findByRole("dialog")).toBeInTheDocument();
  });

  it("filtra só as permanências com possível troca", async () => {
    render(<Photos />, { wrapper });
    await screen.findByText("Possível troca");
    fireEvent.click(screen.getByLabelText("Só possível troca de caminhão"));
    await waitFor(() => expect(api.stayPhotos).toHaveBeenLastCalledWith({ dock: undefined, suspectOnly: true, page: 1, pageSize: 10 }));
  });

  it("configura uma doca com a câmera", async () => {
    render(<Photos />, { wrapper });
    fireEvent.click(await screen.findByRole("button", { name: "Configurar a doca D06" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("button", { name: "Salvar" }));
    await waitFor(() => expect(api.updatePhotos).toHaveBeenCalled());
    expect(api.updatePhotos.mock.calls[0][0]).toEqual({ dockCode: "D06", cameraId: 1, enabled: true });
  });

  it("mostra a foto de teste", async () => {
    api.testPhoto.mockResolvedValue("blob:teste");
    render(<Photos />, { wrapper });
    fireEvent.click(await screen.findByRole("button", { name: "Testar a doca D05" }));
    expect(await screen.findByAltText("Foto de teste da doca D05")).toHaveAttribute("src", "blob:teste");
  });
});
