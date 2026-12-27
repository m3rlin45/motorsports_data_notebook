namespace InfernoCloud.Service;

public sealed partial record TelemetryQuery
{
    // Report measured GPS acceleration on the speed clock. M0 owns sensor selection and IMU corrections.
    private const string Dynamics = """
        clocks AS (
            SELECT session_id,lap_num,recording_id,tick_ms AS t,ord,axis,
                channel='speed_ms' AS anchor, IF(channel=axis,value,NULL) AS support
            FROM samples CROSS JOIN UNNEST(IF(channel='speed_ms',['gps_lat_g','gps_long_g'],[channel])) axis
            WHERE lap_num IS NOT NULL AND channel IN ('speed_ms','gps_lat_g','gps_long_g')
                AND unit=IF(channel='speed_ms','m/s','g')
        ), bracketed AS (
            SELECT *, COUNT(support) OVER series AS n,
                LAST_VALUE(IF(support IS NULL,NULL,STRUCT(t,support AS value)) IGNORE NULLS) OVER (
                    series ORDER BY t, anchor, ord ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS lo,
                FIRST_VALUE(IF(support IS NULL,NULL,STRUCT(t,support AS value)) IGNORE NULLS) OVER (
                    series ORDER BY t, anchor, ord ROWS BETWEEN CURRENT ROW AND UNBOUNDED FOLLOWING) AS hi
            FROM clocks WINDOW series AS (PARTITION BY session_id,recording_id,lap_num,axis)
        ), aligned AS (
            SELECT *, CASE
                WHEN lo.t=t AND n>=2 THEN lo.value
                WHEN n>=2 THEN lo.value+(hi.value-lo.value)*SAFE_DIVIDE(t-lo.t,hi.t-lo.t)
            END AS y
            FROM bracketed WHERE anchor
        ), selected_motion AS (
            SELECT session_id, lap_num, t,
                MAX(IF(axis='gps_lat_g',y,NULL)) AS x, MAX(IF(axis='gps_long_g',y,NULL)) AS y,
                IFNULL(GREATEST(0,t-LAG(t) OVER(PARTITION BY session_id,lap_num ORDER BY t,ord)),0)/1000 AS dt
            FROM aligned GROUP BY session_id,lap_num,recording_id,t,ord
        ), motion AS (
            SELECT session_id, lap_num,
                IF(COUNTIF(x IS NOT NULL AND y IS NOT NULL)>=2,'gps_channel','missing') AS motion_status,
                MAX(ABS(x)) AS peak, MIN(y) AS braking,
                SUM(IF(x>0,x*x*dt,0)) AS xp, SUM(IF(x<0,x*x*dt,0)) AS xn,
                SUM(IF(y>0,y*y*dt,0)) AS yp, SUM(IF(y<0,y*y*dt,0)) AS yn
            FROM selected_motion GROUP BY session_id,lap_num
        ), native_steps AS (
            SELECT *, GREATEST(0,t_session_ms-LAG(t_session_ms) OVER (
                PARTITION BY session_id,lap_num,channel ORDER BY t_session_ms,ord))/1000 AS dt
            FROM samples WHERE lap_num IS NOT NULL
        ), observed AS (
            SELECT *, IF(channel='speed_ms' AND unit='m/s',value,NULL) AS speed,
                IF(channel='brake_bar' AND unit='bar',value,NULL) AS brake,
                IF(channel='throttle_pct' AND unit='%',value,NULL) AS throttle
            FROM native_steps
        ), dynamics AS (
            SELECT session_id,lap_num,
                MIN(speed) AS speed_min_ms, MAX(speed) AS speed_max_ms, AVG(speed) AS speed_mean_ms, COUNT(speed) AS speed_count,
                3.6*AVG(speed) AS speed_kmh_mean, 3.6*MAX(speed) AS speed_kmh_max,
                AVG(brake) AS brake_mean, MAX(brake) AS brake_max, AVG(throttle) AS throttle_mean,
                IF(COUNT(*)>=2,(MAX(t_session_ms)-MIN(t_session_ms))/1000,NULL) AS on_track_s,
                IF(COUNTIF(channel='speed_ms')>=2 AND COUNT(speed)>0,SUM(IF(speed*3.6>5,dt,0)),NULL) AS moving_s,
                IF(COUNTIF(channel='speed_ms')>=2,ARRAY_AGG(3.6*speed IGNORE NULLS ORDER BY t_session_ms,ord LIMIT 1)[SAFE_OFFSET(0)],NULL) AS speed_kmh_first,
                MAX(IF(channel='distance_m' AND unit='m',value,NULL)) AS distance_m
            FROM observed GROUP BY session_id,lap_num
        ), lap_figures AS (
            SELECT l.session_id,l.stint_uuid,l.lap_num,l.end_ms-l.start_ms AS lap_ms,
                d.* EXCEPT(session_id,lap_num,speed_count), IFNULL(speed_count,0) AS speed_count,
                IFNULL(motion_status,'missing') AS motion_status,
                IF(motion_status='gps_channel',peak,NULL) AS lat_g_peak, IF(motion_status='gps_channel',braking,NULL) AS long_g_peak_brake,
                IF(motion_status='gps_channel',xp+xn+yp+yn,NULL) AS heat_proxy,
                IF(motion_status='gps_channel',xp+yn,NULL) AS heat_proxy_fl, IF(motion_status='gps_channel',xn+yn,NULL) AS heat_proxy_fr,
                IF(motion_status='gps_channel',xp+yp,NULL) AS heat_proxy_rl, IF(motion_status='gps_channel',xn+yp,NULL) AS heat_proxy_rr
            FROM laps l LEFT JOIN dynamics d USING(session_id,lap_num)
            LEFT JOIN motion USING(session_id,lap_num)
        )
        """;

    // surface_zone_mean picks the longest native zone clock, breaking ties in
    // channel order. Other clocks contribute only inside finite support.
    private const string Tires = """
        tire_ticks AS (
            SELECT s.session_id,s.lap_num, s.channel, s.ord, s.t_session_ms-l.start_ms AS t,
                REGEXP_EXTRACT(s.channel,r'_(fl|fr|rl|rr)_') AS corner,
                IF(s.unit='kPa',s.value/100,s.value) AS value
            FROM samples s JOIN laps l USING (session_id,lap_num)
            WHERE REGEXP_CONTAINS(s.channel,r'^tpms_press_(fl|fr|rl|rr)_bar$') AND s.unit IN ('bar','kPa')
               OR REGEXP_CONTAINS(s.channel,r'^(tpms_temp_(fl|fr|rl|rr)|surf_temp_(fl|fr|rl|rr)_ch[1-8])_c$') AND s.unit IN ('C','°C')
        ), cells AS (
            SELECT *, STARTS_WITH(channel,'tpms_press_') AS pressure, STARTS_WITH(channel,'tpms_temp_') AS temperature
            FROM tire_ticks WHERE value IS NOT NULL
        ), tpms AS (
            SELECT session_id,lap_num,corner,
                ARRAY_AGG(IF(pressure,value,NULL) IGNORE NULLS ORDER BY t,ord LIMIT 1)[SAFE_OFFSET(0)] AS press_start,
                ARRAY_AGG(IF(pressure,value,NULL) IGNORE NULLS ORDER BY t DESC,ord DESC LIMIT 1)[SAFE_OFFSET(0)] AS press_end,
                MIN(IF(pressure,value,NULL)) AS press_min, MAX(IF(pressure,value,NULL)) AS press_max,
                AVG(IF(pressure,value,NULL)) AS press_mean, MIN(IF(pressure,t/1000,NULL)) AS press_first_valid_s,
                IF(MAX(IF(pressure,t,NULL))-MIN(IF(pressure,t,NULL))>=1000,
                    60000*SAFE_DIVIDE(COVAR_POP(IF(pressure,t,NULL),IF(pressure,value,NULL)),VAR_POP(IF(pressure,t,NULL))),NULL) AS press_rise_bar_per_min,
                ARRAY_AGG(IF(temperature,value,NULL) IGNORE NULLS ORDER BY t,ord LIMIT 1)[SAFE_OFFSET(0)] AS temp_start,
                ARRAY_AGG(IF(temperature,value,NULL) IGNORE NULLS ORDER BY t DESC,ord DESC LIMIT 1)[SAFE_OFFSET(0)] AS temp_end,
                MIN(IF(temperature,value,NULL)) AS temp_min, MAX(IF(temperature,value,NULL)) AS temp_max,
                AVG(IF(temperature,value,NULL)) AS temp_mean, MIN(IF(temperature,t/1000,NULL)) AS temp_first_valid_s
            FROM cells WHERE pressure OR temperature GROUP BY session_id,lap_num,corner
        ), infrared AS (
            SELECT *, COUNT(*) OVER native AS n, ROW_NUMBER() OVER(native ORDER BY t,ord) AS k
            FROM tire_ticks WHERE STARTS_WITH(channel,'surf_temp_')
            WINDOW native AS (PARTITION BY session_id,lap_num,corner,channel)
        ), zones AS (
            SELECT *, FIRST_VALUE(channel) OVER (PARTITION BY session_id,lap_num,corner ORDER BY n DESC,channel) AS main
            FROM infrared
        ), clocks_by_zone AS (
            SELECT *, MAX(IF(channel=main,t,NULL)) OVER (PARTITION BY session_id,lap_num,corner,k) AS target
            FROM zones
        ), zone_rows AS (
            SELECT session_id,lap_num,corner,t,ord,k,zone,channel=main AS anchor,
                IF(channel=main AND zone=main,value,NULL) AS own,
                IF(channel!=main AND zone=channel,value,NULL) AS support,
                LOGICAL_AND(t=target) OVER by_channel AND n=MAX(n) OVER by_corner AS exact
            FROM clocks_by_zone
            CROSS JOIN UNNEST(IF(channel=main,
                ARRAY(SELECT FORMAT('surf_temp_%s_ch%d_c',corner,i) FROM UNNEST(GENERATE_ARRAY(1,8)) i),[channel])) zone
            WINDOW by_channel AS (PARTITION BY session_id,lap_num,corner,channel),
                by_corner AS (PARTITION BY session_id,lap_num,corner)
        ), surrounding AS (
            SELECT *, COUNT(support) OVER series AS valid,
                MAX(support) OVER (PARTITION BY session_id,lap_num,corner,zone,k) AS synced,
                LOGICAL_OR(IF(anchor,NULL,exact)) OVER series AS same_clock,
                LAST_VALUE(IF(support IS NULL,NULL,STRUCT(t,support AS v)) IGNORE NULLS) OVER (
                    series ORDER BY t,anchor,ord ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS a,
                FIRST_VALUE(IF(support IS NULL,NULL,STRUCT(t,support AS v)) IGNORE NULLS) OVER (
                    series ORDER BY t,anchor,ord ROWS BETWEEN CURRENT ROW AND UNBOUNDED FOLLOWING) AS b
            FROM zone_rows WINDOW series AS (PARTITION BY session_id,lap_num,corner,zone)
        ), surface_ticks AS (
            SELECT session_id,lap_num,corner,k, AVG(CASE WHEN own IS NOT NULL THEN own
                WHEN same_clock THEN synced WHEN valid<2 THEN NULL WHEN a.t=t THEN a.v
                ELSE a.v+(b.v-a.v)*SAFE_DIVIDE(t-a.t,b.t-a.t) END) AS surface
            FROM surrounding WHERE anchor GROUP BY session_id,lap_num,corner,k
        ), surface AS (
            SELECT session_id,lap_num,corner,MIN(surface) AS surf_min,MAX(surface) AS surf_max,AVG(surface) AS surf_mean
            FROM surface_ticks GROUP BY session_id,lap_num,corner
        ), corner_figures AS (
            SELECT l.session_id,l.stint_uuid,l.lap_num,corner, tpms.* EXCEPT(session_id,lap_num,corner),
                surf_min,surf_max,surf_mean
            FROM (SELECT session_id,stint_uuid,lap_num,corner FROM laps CROSS JOIN UNNEST(['fl','fr','rl','rr']) corner) l
            LEFT JOIN tpms USING(session_id,lap_num,corner)
            LEFT JOIN surface USING(session_id,lap_num,corner)
        )
        """;
}
