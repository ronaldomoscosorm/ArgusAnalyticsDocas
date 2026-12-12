-- Remove a contagem de pessoas, inclusive as passagens já calculadas. Não toca nas docas nem nos eventos brutos.
do $$
begin
  if exists (select 1 from pg_extension where extname = 'pg_cron') then
    perform cron.unschedule(jobid) from cron.job where jobname = 'argus-contagem-pessoas';
  end if;
end $$;
drop view if exists public.v_people_hourly, public.v_people_today;
drop schema if exists people cascade;
notify pgrst, 'reload schema';
