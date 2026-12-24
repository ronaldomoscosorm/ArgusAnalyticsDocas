-- Desfaz fotos-permanencias.sql. O botão Ver fotos do painel deixa de funcionar e o coletor avisa que a tabela não existe.
-- A tabela e as fotos são mantidas. Para apagar tudo, sem volta: drop table argus.stay_photos;
begin;
set local lock_timeout = '5s';
drop function if exists public.fotos_permanencia(uuid, int, text, timestamptz, timestamptz);
drop function if exists org.can_see_photos(uuid);
notify pgrst, 'reload schema';
commit;
-- A agenda que apaga fotos com mais de 90 dias continua ativa, porque as fotos ficam. Se apagar a tabela, retire também:
--   select cron.unschedule('argus-fotos-prazo');
