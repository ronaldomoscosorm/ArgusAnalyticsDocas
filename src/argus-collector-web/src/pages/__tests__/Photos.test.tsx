import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactNode } from "react";
import Photos from "@/pages/Photos";
import { collectorApi } from "@/lib/collectorApi";
import type { PhotoOverview, StayPhotoPage, StayPhotoSetView, StaySwapView } from "@/lib/types";

vi.mock("@/lib/collectorApi", () => ({
  collectorApi: {
    photos: vi.fn(), updatePhotos: vi.fn(), removePhotos: vi.fn(), testPhoto: vi.fn(), stayPhotos: vi.fn(), decideStay: vi.fn(), decideSwap: vi.fn(), setPhotoAiKey: vi.fn(), removePhotoAiKey: vi.fn(),
    photoUrl: (id: number) => `http://coletor/api/photos/${id}`,
  },
}));
vi.mock("sonner", () => ({ toast: { success: vi.fn(), error: vi.fn(), warning: vi.fn() } }));
const api = vi.mocked(collectorApi);
const wrapper = ({ children }: { children: ReactNode }) => (
  <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{children}</QueryClientProvider>
);

const overview: PhotoOverview = {
  captureIntervalSeconds: 60, retentionDays: 30, storedPhotos: 6, storedBytes: 1_200_000, similarityThreshold: 0.68,
  ai: { hasKey: false, model: "claude-opus-5-6", callsToday: 0, maxCallsPerDay: 200, lastAnswerUtc: null, lastError: null },
  upload: { pending: 2, lastUploadUtc: null, lastError: "Rode docs/fotos-permanencias.sql." },
  defaultRegion: { x: 0.48, y: 0.19, width: 0.27, height: 0.73 },
  cameras: [{ cameraId: 1, name: "Doca 5", host: "172.16.0.222" }],
  docks: [
    { dockCode: "D05", situation: "Amarelo", occupied: true, cameraName: "Doca 5", state: "Capturing",
      options: { cameraId: 1, enabled: true, region: null, autoJoin: false, autoJoinThreshold: 0.85, liveCheck: false, aiCheck: false, cloudUpload: false },
      currentStayStartUtc: "2026-12-21T12:30:00Z", currentPhotos: 4, lastCaptureUtc: "2026-12-21T12:33:00Z", lastError: null, nextAttemptUtc: null },
    { dockCode: "D06", situation: "Livre", occupied: false, options: null, cameraName: null, state: "Disabled",
      currentStayStartUtc: null, currentPhotos: 0, lastCaptureUtc: null, lastError: null, nextAttemptUtc: null },
  ],
};

const base: Omit<StayPhotoSetView, "id" | "stayStartUtc"> = {
  dockCode: "D05", stayEndUtc: "2026-12-22T08:42:50Z", durationSeconds: 2072, level: "Amarelo", suspect: false, reasons: [], finalized: true,
  photos: [
    { id: 21, kind: "Entry", capturedAtUtc: "2026-12-22T08:09:00Z", note: "Entrada", bytes: 200000 },
    { id: 22, kind: "Exit", capturedAtUtc: "2026-12-22T08:42:12Z", note: "Saída", bytes: 200000 },
  ],
  sameTruckScore: null, sameTruckPhotoId: null, previousEndUtc: null, alreadySinceUtc: null, alreadyScore: null, alreadyPhotoId: null,
  decision: "None", decisionAutomatic: false, decidedAtUtc: null, decisionPending: false, decisionError: null, canJoin: true, aiVerdict: null, aiReason: null, swaps: [],
};
const same: StayPhotoSetView = { ...base, id: 20, stayStartUtc: "2026-12-22T08:08:21Z", sameTruckScore: 0.83, sameTruckPhotoId: 19, previousEndUtc: "2026-12-22T08:00:45Z" };
const already: StayPhotoSetView = { ...base, id: 12, stayStartUtc: "2026-12-22T06:23:36Z", alreadySinceUtc: "2026-12-22T06:04:41Z", alreadyScore: 0.95, alreadyPhotoId: 9 };
const plain: StayPhotoSetView = { ...base, id: 30, stayStartUtc: "2026-12-22T09:00:33Z" };
const joined: StayPhotoSetView = { ...same, decision: "Joined", decisionPending: true, decisionError: "Sem conexão com o Supabase." };
const page = (items: StayPhotoSetView[]): StayPhotoPage => ({ total: items.length, page: 1, pageSize: 10, items });

beforeEach(() => {
  vi.clearAllMocks();
  URL.revokeObjectURL = vi.fn();
  api.photos.mockResolvedValue(overview);
  api.updatePhotos.mockResolvedValue(overview);
  api.stayPhotos.mockResolvedValue(page([same, already, plain]));
  api.decideStay.mockResolvedValue({ ...same, decision: "Joined" });
});

const card = async (text: RegExp) => (await screen.findByText(text)).closest("div.rounded-lg") as HTMLElement;

describe("Fotos", () => {
  it("mostra a situação, a região e a junção de cada doca", async () => {
    render(<Photos />, { wrapper });
    const d05 = (await screen.findAllByText("D05")).map((e) => e.closest("tr")).find(Boolean) as HTMLElement;
    expect(within(d05).getByText("tirando fotos")).toBeInTheDocument();
    expect(within(d05).getByText(/região padrão · junção manual/)).toBeInTheDocument();
    const d06 = screen.getByText("D06").closest("tr") as HTMLElement;
    expect(within(d06).queryByRole("button", { name: /Testar/ })).not.toBeInTheDocument();
    expect(api.stayPhotos).toHaveBeenLastCalledWith({ dock: undefined, filter: "marked", page: 1, pageSize: 10 });
  });

  it("mostra o mesmo caminhão lado a lado e junta os tempos", async () => {
    render(<Photos />, { wrapper });
    const item = await card(/Provável mesmo caminhão · 0,83/);
    const images = within(item).getAllByRole("img").map((i) => i.getAttribute("src"));
    expect(images.slice(0, 2)).toEqual(["http://coletor/api/photos/19", "http://coletor/api/photos/21"]);
    fireEvent.click(within(item).getByRole("button", { name: "Juntar os tempos" }));
    await waitFor(() => expect(api.decideStay).toHaveBeenCalledWith({ setId: 20, action: "Join" }, expect.anything()));
  });

  it("ajusta a entrada quando o caminhão já estava na doca", async () => {
    render(<Photos />, { wrapper });
    const item = await card(/Já estava na doca às/);
    fireEvent.click(within(item).getByRole("button", { name: /Ajustar a entrada para/ }));
    await waitFor(() => expect(api.decideStay.mock.calls[0][0]).toEqual({ setId: 12, action: "AdjustStart" }));
  });

  it("pede confirmação para juntar sem marcação", async () => {
    render(<Photos />, { wrapper });
    const buttons = await screen.findAllByRole("button", { name: /Juntar com a anterior/ });
    fireEvent.click(buttons[buttons.length - 1]);                                   // a permanência sem marcação (id 30)
    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).getByText(/não indicou o mesmo caminhão/)).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole("button", { name: "Juntar" }));
    await waitFor(() => expect(api.decideStay.mock.calls[0][0]).toEqual({ setId: 30, action: "Join" }));
  });

  it("mostra o vazio com as fotos de antes e depois e separa", async () => {
    const swap: StaySwapView = { id: 7, fromUtc: "2026-12-22T09:20:03Z", toUtc: "2026-12-22T09:20:59Z", gapSeconds: 55.9, colorScore: 0.74, beforePhotoId: 41, afterPhotoId: 42,
      state: "Open", automatic: false, decidedAtUtc: null, pending: false, error: null, aiVerdict: "Uncertain", aiReason: null };
    const stay: StayPhotoSetView = { ...plain, id: 40, stayEndUtc: "2026-12-22T09:50:59Z", suspect: true, swaps: [swap] };
    api.stayPhotos.mockResolvedValue(page([stay]));
    api.decideSwap.mockResolvedValue({ ...stay, swaps: [{ ...swap, state: "Split" }] });
    const view = render(<Photos />, { wrapper });
    const box = await screen.findByTestId("swap-7");
    expect(box).toHaveTextContent("Vaga vazia por 56 s, de 06:20:03 a 06:20:59 · semelhança de cor 0,74");
    expect(box).toHaveTextContent("Claude: não deu para saber.");
    expect(within(box).getAllByRole("img").map((i) => i.getAttribute("src"))).toEqual(["http://coletor/api/photos/41", "http://coletor/api/photos/42"]);
    fireEvent.click(within(box).getByRole("button", { name: "Separar" }));
    await waitFor(() => expect(api.decideSwap.mock.calls[0][0]).toEqual({ setId: 40, swapId: 7, action: "Split" }));
    view.unmount();

    api.stayPhotos.mockResolvedValue(page([{ ...stay, swaps: [{ ...swap, state: "Split", automatic: true, pending: true, error: "Rode docs/separar-caminhoes.sql" }] }]));
    render(<Photos />, { wrapper });
    const done = await screen.findByTestId("swap-7");
    expect(done).toHaveTextContent(/Separados automaticamente: 06:00:33 a 06:20:03 .* e 06:20:59 a 06:50:59/);
    expect(done).toHaveTextContent("Rode docs/separar-caminhoes.sql");
    expect(screen.getByText("2 caminhões")).toBeInTheDocument();
    fireEvent.click(within(done).getByRole("button", { name: /Desfazer/ }));
    await waitFor(() => expect(api.decideSwap.mock.calls[1][0]).toEqual({ setId: 40, swapId: 7, action: "Undo" }));
  });

  it("mostra a decisão pendente e permite desfazer", async () => {
    api.stayPhotos.mockResolvedValue(page([joined]));
    render(<Photos />, { wrapper });
    expect(await screen.findByText("Tempos juntados com a permanência anterior")).toBeInTheDocument();
    expect(screen.getByText("aguardando envio ao Supabase")).toBeInTheDocument();
    expect(screen.getByText("Sem conexão com o Supabase.")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: /Desfazer/ }));
    await waitFor(() => expect(api.decideStay.mock.calls[0][0]).toEqual({ setId: 20, action: "Undo" }));
  });

  it("configura a câmera, a região padrão e a junção automática", async () => {
    render(<Photos />, { wrapper });
    fireEvent.click(await screen.findByRole("button", { name: "Configurar a doca D05" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByLabelText("Conferir por foto antes de liberar a doca"));
    fireEvent.click(within(dialog).getByLabelText(/Juntar os tempos automaticamente/));
    fireEvent.click(within(dialog).getByLabelText("Enviar as fotos de entrada e saída para o painel"));
    fireEvent.change(within(dialog).getByLabelText("a partir da nota"), { target: { value: "0.9" } });
    fireEvent.click(within(dialog).getByRole("button", { name: "Salvar" }));
    await waitFor(() => expect(api.updatePhotos).toHaveBeenCalled());
    expect(api.updatePhotos.mock.calls[0][0]).toEqual({ dockCode: "D05", cameraId: 1, enabled: true, region: null, autoJoin: true, autoJoinThreshold: 0.9, liveCheck: true, aiCheck: false, cloudUpload: true });
  });

  it("só libera a consulta ao Claude na doca depois de gravar a chave", async () => {
    render(<Photos />, { wrapper });
    fireEvent.click(await screen.findByRole("button", { name: "Configurar a doca D05" }));
    expect(within(await screen.findByRole("dialog")).getByLabelText(/Consultar o Claude/)).toBeDisabled();
    fireEvent.click(screen.getByRole("button", { name: "Cancelar" }));

    api.setPhotoAiKey.mockResolvedValue({ ...overview, ai: { ...overview.ai, hasKey: true, callsToday: 3 } });
    fireEvent.change(await screen.findByLabelText("Chave da API"), { target: { value: " chave " } });
    fireEvent.click(screen.getByRole("button", { name: "Conferir e gravar" }));
    expect(await screen.findByText(/Consultas hoje: 3 de 200/)).toBeInTheDocument();
    expect(api.setPhotoAiKey.mock.calls[0][0]).toBe("chave");
    expect(screen.getByLabelText("Chave da API")).toHaveValue("");
    fireEvent.click(screen.getByRole("button", { name: "Configurar a doca D05" }));
    expect(within(await screen.findByRole("dialog")).getByLabelText(/Consultar o Claude/)).toBeEnabled();
  });

  it("avisa quando as fotos não chegam ao painel", async () => {
    render(<Photos />, { wrapper });
    expect(await screen.findByText(/2 permanência\(s\) aguardando envio\. Rode docs\/fotos-permanencias\.sql\./)).toBeInTheDocument();
  });

  it("mostra a resposta do Claude na permanência", async () => {
    api.stayPhotos.mockResolvedValue(page([{ ...same, aiVerdict: "SameTruck", aiReason: "Mesma cabine branca." }]));
    render(<Photos />, { wrapper });
    expect(await screen.findByText(/Claude: mesmo caminhão da permanência anterior\. Mesma cabine branca\./)).toBeInTheDocument();
  });

  it("vai para a página seguinte e continua nela", async () => {
    const many = Array.from({ length: 25 }, (_, i) => ({ ...plain, id: 100 + i }));
    api.stayPhotos.mockImplementation(async (f) => ({ total: 25, page: f.page ?? 1, pageSize: 10, items: many.slice(((f.page ?? 1) - 1) * 10, (f.page ?? 1) * 10) }));
    render(<Photos />, { wrapper });
    expect(await screen.findByText(/página 1 de 3/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Próxima" }));
    expect(await screen.findByText(/página 2 de 3/)).toBeInTheDocument();
    await waitFor(() => expect(api.stayPhotos).toHaveBeenLastCalledWith({ dock: undefined, filter: "marked", page: 2, pageSize: 10 }));
    await new Promise((r) => setTimeout(r, 300));
    expect(screen.getByText(/página 2 de 3/)).toBeInTheDocument();
  });

  it("mostra a foto de teste", async () => {
    api.testPhoto.mockResolvedValue("blob:teste");
    render(<Photos />, { wrapper });
    fireEvent.click(await screen.findByRole("button", { name: "Testar a doca D05" }));
    expect(await screen.findByAltText("Foto de teste da doca D05")).toHaveAttribute("src", "blob:teste");
  });
});
