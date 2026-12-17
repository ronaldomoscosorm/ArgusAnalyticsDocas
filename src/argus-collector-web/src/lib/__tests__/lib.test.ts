import { afterEach, describe, expect, it, vi } from "vitest";
import { formatBytes, formatDuration, formatUtcBR, localInputHoursAgo, toLocalInput } from "@/lib/dateBR";
import { ApiError, apiGet, buildUrl } from "@/lib/apiClient";

describe("dateBR", () => {
  it("exibe UTC no horário de Brasília", () => {
    expect(formatUtcBR("2026-12-07T21:04:53Z")).toBe("07/12/2026 18:04:53");
    expect(formatUtcBR(null)).toBe("—");
  });

  it("formata durações e tamanhos", () => {
    expect(formatDuration(3725)).toBe("01:02:05");
    expect(formatDuration(90061)).toBe("1d 01:01:01");
    expect(formatBytes(1536)).toBe("1,5 KB");
  });

  it("monta o valor do campo datetime-local no horário do navegador", () => {
    expect(toLocalInput(new Date(2026, 0, 5, 7, 3))).toBe("2026-01-05T07:03");
    const now = new Date(2026, 11, 16, 15, 30).getTime();
    expect(localInputHoursAgo(24, now)).toBe("2026-12-15T15:30");
  });
});

describe("apiClient", () => {
  afterEach(() => vi.restoreAllMocks());

  it("ignora parâmetros vazios na query string", () => {
    const url = new URL(buildUrl("/api/events", { sessionId: 3, topic: "", scenario: undefined }));
    expect(url.pathname).toBe("/api/events");
    expect(url.search).toBe("?sessionId=3");
  });

  it("propaga status e data do envelope em erro (409 da retenção)", async () => {
    const preview = { affectedMessages: 12 };
    vi.spyOn(globalThis, "fetch").mockResolvedValue(
      new Response(JSON.stringify({ success: false, message: "Redução requer confirmação", data: preview, count: null, traceId: "t1" }), { status: 409 })
    );

    const error = await apiGet("/api/x").catch((e) => e);
    expect(error).toBeInstanceOf(ApiError);
    expect(error.status).toBe(409);
    expect(error.message).toBe("Redução requer confirmação");
    expect(error.data).toEqual(preview);
  });

  it("explica quando o serviço está inacessível", async () => {
    vi.spyOn(globalThis, "fetch").mockRejectedValue(new TypeError("Failed to fetch"));
    await expect(apiGet("/api/x")).rejects.toThrow(/Serviço do coletor inacessível/);
  });
});
