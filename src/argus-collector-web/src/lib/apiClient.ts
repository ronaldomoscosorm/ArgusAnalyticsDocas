/**
 * Cliente HTTP padrão R&M, adaptado ao envelope da API do coletor.
 *
 * A interface é servida pelo próprio serviço, na mesma origem da API; por isso a
 * URL base padrão é a origem da página. `VITE_API_BASE_URL` só é necessário se a
 * API estiver em outro endereço.
 */

const BASE_URL = import.meta.env.VITE_API_BASE_URL || window.location.origin;

const QUERY_LOG_ENABLED = String(import.meta.env.VITE_API_QUERY_LOG ?? "").toLowerCase() === "true";

/** Envelope padrão das respostas da API. */
export type ApiResponse<T> = {
  success: boolean;
  message: string;
  data: T | null;
  count: number | null;
  traceId: string | null;
};

/** Erro de API com status HTTP e o `data` do envelope (ex.: prévia de retenção no 409). */
export class ApiError extends Error {
  constructor(
    message: string,
    public readonly status: number,
    public readonly data: unknown = null,
    public readonly traceId: string | null = null
  ) {
    super(message);
  }
}

export type QueryParams = Record<string, string | number | boolean | undefined | null>;

/** URL absoluta com query string; ignora valores vazios. */
export const buildUrl = (path: string, params: QueryParams = {}): string => {
  const url = new URL(path, BASE_URL);
  Object.entries(params).forEach(([k, v]) => {
    if (v !== undefined && v !== null && v !== "") url.searchParams.set(k, String(v));
  });
  return url.toString();
};

const parse = async <T,>(res: Response): Promise<ApiResponse<T>> => {
  let body: ApiResponse<T> | null = null;
  try {
    body = (await res.json()) as ApiResponse<T>;
  } catch {
    body = null;
  }

  if (!res.ok || !body || body.success === false) {
    const message = body?.message || `Falha na requisição (HTTP ${res.status} ${res.statusText})`;
    throw new ApiError(message, res.status, body?.data ?? null, body?.traceId ?? null);
  }
  return body;
};

const send = async <T,>(method: string, path: string, init: RequestInit = {}, params: QueryParams = {}) => {
  const url = buildUrl(path, params);
  if (QUERY_LOG_ENABLED) console.log(`%c[API]%c ${method} ${url}`, "color:#2dd4a8;font-weight:bold;", "color:inherit;");
  let res: Response;
  try {
    res = await fetch(url, { method, ...init, headers: { Accept: "application/json", ...(init.headers ?? {}) } });
  } catch {
    throw new ApiError("Serviço do coletor inacessível. Verifique se o serviço Windows está em execução.", 0);
  }
  return parse<T>(res);
};

export const apiGet = <T,>(path: string, params: QueryParams = {}) => send<T>("GET", path, {}, params);

export const apiSend = <T,>(method: "POST" | "PUT" | "DELETE", path: string, body?: unknown) =>
  send<T>(method, path, body === undefined ? {} : { body: JSON.stringify(body), headers: { "Content-Type": "application/json" } });

/** Envio multipart (o navegador define o Content-Type com boundary). */
export const apiUpload = <T,>(path: string, form: FormData) => send<T>("POST", path, { body: form });
