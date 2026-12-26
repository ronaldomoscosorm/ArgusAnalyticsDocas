-- Desfaz docs/indicadores-diarios.sql. O painel continua funcionando, sem os gráficos por dia.
begin;
drop function if exists public.indicadores_diarios_site(uuid, date, date, text, boolean, text);
drop function if exists public.indicadores_diarios(date, date, text, boolean, text);
commit;
notify pgrst, 'reload schema';
