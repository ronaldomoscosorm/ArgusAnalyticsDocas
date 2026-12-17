/// <reference types="vite/client" />

interface ImportMetaEnv {
  readonly VITE_CLIENT_NAME: string;
  readonly VITE_BRAND_PRIMARY_HEX: string;
  readonly VITE_BRAND_ACCENT_HEX?: string;
  readonly VITE_API_BASE_URL: string;
  readonly VITE_API_QUERY_LOG?: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}

declare module "*.png" {
  const src: string;
  export default src;
}

declare module "*.svg" {
  const src: string;
  export default src;
}

declare module "*.jpg" {
  const src: string;
  export default src;
}
