-- Desfaz docs/turnos-turmas.sql.
-- Remove as pesquisas e a classificação por turno e turma. As tabelas de configuração só saem com o bloco final, que está comentado:
-- apagá-las apaga a configuração feita pelo cliente, e o coletor 1.0.25+ as recria vazias se tiver permissão para isso.

begin;

drop function if exists public.turnos_configurados(uuid);
drop function if exists public.resumo_turnos(date, date, uuid, text, boolean);
drop function if exists public.pesquisa_permanencias(date, date, uuid, text, text, text, time, time, boolean);
drop view if exists public.v_stays_turno;
drop function if exists public.turno_turma(uuid, timestamptz);

commit;

-- Para apagar também a configuração (irreversível), rode separadamente:
--   drop table if exists argus.shift_config_log, argus.shift_overrides, argus.shift_configs;
