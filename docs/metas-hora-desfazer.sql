-- Desfaz metas-hora.sql. ATENÇÃO: apaga as metas gravadas. O painel continua funcionando, sem a meta.
begin;
drop function if exists public.salvar_metas_hora(uuid, date, jsonb);
drop function if exists public.metas_hora(uuid, date);
drop table if exists org.hour_goals;
notify pgrst, 'reload schema';
commit;
