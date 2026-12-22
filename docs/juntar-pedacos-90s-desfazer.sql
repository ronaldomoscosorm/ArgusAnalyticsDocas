-- Desfaz juntar-pedacos-90s.sql: volta org.v_stays_merged à definição de 22/12/2026, antes da regra dos pedaços.
create or replace view org.v_stays_merged with (security_invoker = true) as
 WITH base AS (
         SELECT s.collector_id, s.camera_id, s.dock_code, s.start_utc, s.end_utc, s.duration_seconds, s.level, s.end_status,
            s.start_uncertain, s.drops_merged, s.longest_drop_seconds, s.gap_tolerance_seconds, s.minimum_duration_seconds, s.updated_at_utc,
            COALESCE(r.min_truck_seconds, 600) AS min_seconds,
            COALESCE(r.merge_gap_seconds, 60) AS gap_seconds,
            max(s.end_utc) OVER (PARTITION BY s.collector_id, s.camera_id, s.dock_code ORDER BY s.start_utc ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING) AS prev_end
           FROM argus.dock_stays s
             LEFT JOIN org.collector_sites cs ON cs.collector_id = s.collector_id
             LEFT JOIN org.stay_rules r ON r.site_id = cs.site_id
          WHERE s.collector_id = ANY ((( SELECT org.visible_collectors() AS visible_collectors))::uuid[])
        ), marked AS (
         SELECT b.collector_id, b.camera_id, b.dock_code, b.start_utc, b.end_utc, b.duration_seconds, b.level, b.end_status,
            b.start_uncertain, b.drops_merged, b.longest_drop_seconds, b.gap_tolerance_seconds, b.minimum_duration_seconds, b.updated_at_utc,
            b.min_seconds, b.gap_seconds, b.prev_end,
            sum(CASE WHEN b.prev_end IS NULL OR b.start_utc > (b.prev_end + make_interval(secs => b.gap_seconds::double precision)) THEN 1 ELSE 0 END)
              OVER (PARTITION BY b.collector_id, b.camera_id, b.dock_code ORDER BY b.start_utc) AS grp
           FROM base b
        ), grouped AS (
         SELECT m.collector_id, m.camera_id, m.dock_code,
            min(m.start_utc) AS start_utc,
            max(m.end_utc) AS end_utc,
            (array_agg(m.end_status ORDER BY m.end_utc DESC, m.updated_at_utc DESC, m.start_utc))[1] AS end_status,
            (array_agg(m.start_uncertain ORDER BY m.start_utc))[1] AS start_uncertain,
            (COALESCE(sum(m.drops_merged) FILTER (WHERE m.prev_end IS NULL OR m.start_utc >= m.prev_end), 0::bigint)
              + count(*) FILTER (WHERE m.start_utc >= m.prev_end AND m.start_utc <= (m.prev_end + make_interval(secs => m.gap_seconds::double precision))))::integer AS drops_merged,
            GREATEST(max(m.longest_drop_seconds), max(EXTRACT(epoch FROM m.start_utc - m.prev_end))
              FILTER (WHERE m.start_utc <= (m.prev_end + make_interval(secs => m.gap_seconds::double precision)))::double precision) AS longest_drop_seconds,
            max(m.gap_tolerance_seconds) AS gap_tolerance_seconds,
            max(m.minimum_duration_seconds) AS minimum_duration_seconds,
            max(m.updated_at_utc) AS updated_at_utc,
            max(m.min_seconds) AS min_seconds
           FROM marked m
          GROUP BY m.collector_id, m.camera_id, m.dock_code, m.grp
        )
 SELECT g.collector_id, g.camera_id, g.dock_code, g.start_utc, g.end_utc, g.end_status, g.start_uncertain, g.drops_merged, g.longest_drop_seconds,
    g.gap_tolerance_seconds, g.minimum_duration_seconds, g.updated_at_utc, g.min_seconds, d.duration_seconds,
        CASE
            WHEN d.duration_seconds >= 4260::double precision THEN 'Roxo'::text
            WHEN d.duration_seconds >= 3360::double precision THEN 'Vermelho'::text
            WHEN d.duration_seconds >= 2460::double precision THEN 'Laranja'::text
            WHEN d.duration_seconds >= 30::double precision THEN 'Amarelo'::text
            ELSE NULL::text
        END AS level
   FROM grouped g
     CROSS JOIN LATERAL ( SELECT EXTRACT(epoch FROM g.end_utc - g.start_utc)::double precision AS duration_seconds) d;

-- A coluna fragment_gap_seconds pode ficar (não é usada pela view antiga). Para remover:
-- alter table org.stay_rules drop column fragment_gap_seconds;
