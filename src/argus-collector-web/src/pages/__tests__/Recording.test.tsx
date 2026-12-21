import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactNode } from "react";
import Recording from "@/pages/Recording";
import { collectorApi } from "@/lib/collectorApi";
import type { RecordingOverview } from "@/lib/types";

vi.mock("@/lib/collectorApi", () => ({
  collectorApi: { recording: vi.fn(), updateRecording: vi.fn(), removeRecording: vi.fn(), testRecording: vi.fn() },
}));
vi.mock("sonner", () => ({ toast: { success: vi.fn(), error: vi.fn() } }));
const api = vi.mocked(collectorApi);
const wrapper = ({ children }: { children: ReactNode }) => (
  <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{children}</QueryClientProvider>
);

const overview: RecordingOverview = {
  holdSeconds: 90, refreshIntervalSeconds: 20, testSeconds: 10,
  cameras: [{ cameraId: 1, name: "Doca 1", host: "172.16.0.222" }],
  docks: [
    { dockCode: "D01", situation: "Amarelo", occupied: true, options: { cameraId: 1, port: 3, enabled: true }, cameraName: "Doca 1", state: "Active",
      activeSinceUtc: "2026-12-18T15:00:00Z", lastSentUtc: "2026-12-18T15:00:20Z", lastError: null, nextAttemptUtc: null, testUntilUtc: null },
    { dockCode: "D02", situation: "Livre", occupied: false, options: null, cameraName: null, state: "Disabled",
      activeSinceUtc: null, lastSentUtc: null, lastError: null, nextAttemptUtc: null, testUntilUtc: null },
  ],
};

beforeEach(() => {
  vi.clearAllMocks();
  api.recording.mockResolvedValue(overview);
  api.updateRecording.mockResolvedValue(overview);
  api.testRecording.mockResolvedValue(overview);
});

describe("Gravação", () => {
  it("mostra a situação e o sinal de cada doca", async () => {
    render(<Recording />, { wrapper });
    const d01 = (await screen.findByText("D01")).closest("tr") as HTMLElement;
    expect(within(d01).getByText("gravando")).toBeInTheDocument();
    expect(within(d01).getByText("Doca 1 · entrada 3")).toBeInTheDocument();
    expect(within(d01).getByText(/com caminhão/)).toBeInTheDocument();
    const d02 = screen.getByText("D02").closest("tr") as HTMLElement;
    expect(within(d02).getByText("não configurado")).toBeInTheDocument();
    expect(within(d02).queryByRole("button", { name: /Testar/ })).not.toBeInTheDocument();
    expect(screen.getByText(/religa a cada 20 s com prazo de 90 s/)).toBeInTheDocument();
  });

  it("configura uma doca com a câmera e a entrada", async () => {
    render(<Recording />, { wrapper });
    fireEvent.click(await screen.findByRole("button", { name: "Configurar a doca D02" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.change(within(dialog).getByLabelText("Entrada virtual"), { target: { value: "4" } });
    fireEvent.click(within(dialog).getByRole("button", { name: "Salvar" }));
    await waitFor(() => expect(api.updateRecording).toHaveBeenCalled());
    expect(api.updateRecording.mock.calls[0][0]).toEqual({ dockCode: "D02", cameraId: 1, port: 4, enabled: true });
  });

  it("não aceita entrada fora de 1 a 64", async () => {
    render(<Recording />, { wrapper });
    fireEvent.click(await screen.findByRole("button", { name: "Configurar a doca D01" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.change(within(dialog).getByLabelText("Entrada virtual"), { target: { value: "65" } });
    fireEvent.click(within(dialog).getByRole("button", { name: "Salvar" }));
    expect(await within(dialog).findByText("De 1 a 64.")).toBeInTheDocument();
    expect(api.updateRecording).not.toHaveBeenCalled();
  });

  it("testa a entrada de uma doca", async () => {
    render(<Recording />, { wrapper });
    fireEvent.click(await screen.findByRole("button", { name: "Testar a doca D01" }));
    await waitFor(() => expect(api.testRecording).toHaveBeenCalled());
    expect(api.testRecording.mock.calls[0][0]).toBe("D01");
  });
});
