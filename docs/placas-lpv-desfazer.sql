-- =====================================================================
-- Desfaz placas-lpv.sql: remove as views e as políticas de leitura das placas.
-- As tabelas e os dados ficam (o coletor continua gravando). Para apagar também os dados,
-- rode as duas linhas comentadas no fim, sabendo que o coletor recria as tabelas vazias se usar o usuário administrador.
-- =====================================================================
begin;
drop view if exists public.v_dock_stay_plates;
drop view if exists public.v_plate_reads;
drop policy if exists lovable_read on argus.plate_reads;
drop policy if exists lovable_read on argus.plate_dock_links;
revoke all on argus.plate_reads, argus.plate_dock_links from anon, authenticated;
notify pgrst, 'reload schema';
commit;

-- drop table if exists argus.plate_reads;
-- drop table if exists argus.plate_dock_links;
