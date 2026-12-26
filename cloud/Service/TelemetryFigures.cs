namespace InfernoCloud.Service;

public sealed partial record TelemetryQuery
{
    private const string DynamicsFields = "speed_kmh_mean speed_kmh_max speed_kmh_first brake_mean brake_max throttle_mean on_track_s moving_s distance_m "
        + "lat_g_peak long_g_peak_brake heat_proxy heat_proxy_fl heat_proxy_fr heat_proxy_rl heat_proxy_rr";
    private const string TireFields = "press_start press_end press_min press_max press_mean press_rise_bar_per_min press_first_valid_s "
        + "temp_start temp_end temp_min temp_max temp_mean temp_first_valid_s surf_min surf_max surf_mean";

    // tire_etl.kinematics.session_kinematics: GPS-channel acceleration goes on the speed
    // clock, the other IMU axis on the selected lateral_axis clock. Keep invalid anchor rows
    // for dt, and restrict interpolation support to authorized laps in this recording.
    private const string Dynamics = """
        sensor AS (
            SELECT s.*, JSON_VALUE(v.verdict,'$.accel_source') AS src, JSON_VALUE(verdict,'$.gps_fallback') AS gps,
                CAST(JSON_VALUE(verdict,'$.imu_rot_deg') AS FLOAT64) * ACOS(-1)/180 AS rot,
                IFNULL(JSON_VALUE(verdict,'$.windows'),'') AS codes,
                CAST(JSON_VALUE(verdict,'$.window_first') AS INT64) AS initial,
                CAST(JSON_VALUE(verdict,'$.window_s') AS FLOAT64) AS seconds
            FROM samples s JOIN (SELECT * FROM visible QUALIFY COUNT(DISTINCT recording_id) OVER (PARTITION BY session_id)=1) v
                ON s.session_id=v.session_id AND s.recording_id=v.recording_id
                AND s.stint_uuid=v.stint_id AND s.tick_ms>=v.low AND s.tick_ms<v.high
            WHERE s.lap_num IS NOT NULL AND s.channel IN ('speed_ms','lat_g','long_g','gps_lat_g','gps_long_g')
                AND v.fingerprint IS NOT NULL AND NOT v.mapped
        ), scored AS (
            SELECT *, IF(src='imu_swapped','long_g','lat_g') AS lateral_axis,
                IF(src='imu_swapped','lat_g','long_g') AS inline_axis,
                IF(src IN ('imu','imu_swapped','imu_rotated'), gps, src) AS fallback,
                IF(codes='',IF(STARTS_WITH(src,'imu'),'I','G'),
                   IF(FLOOR(tick_ms/1000/seconds)<initial,'-',SUBSTR(codes, CAST(FLOOR(tick_ms/1000/seconds) AS INT64)-initial+1,1))) AS choice
            FROM sensor WHERE unit=IF(channel='speed_ms','m/s','g')
        ), clocks AS (
            SELECT session_id,lap_num,recording_id,tick_ms AS t,ord,axis,src,rot,fallback,choice,
                channel IN ('speed_ms',lateral_axis) AS anchor,
                IF(channel=lateral_axis,value,NULL) AS base, IF(channel=axis,value,NULL) AS support
            FROM scored CROSS JOIN UNNEST(
                CASE WHEN channel='speed_ms' THEN ['gps_lat_g','gps_long_g']
                     WHEN channel=lateral_axis THEN [inline_axis] ELSE [channel] END
            ) axis
            WHERE STARTS_WITH(channel,'gps_') OR channel='speed_ms' AND choice IN ('G','D')
               OR channel IN ('lat_g','long_g') AND choice='I' AND src IN ('imu','imu_swapped','imu_rotated')
        ), bracketed AS (
            SELECT *, COUNT(support) OVER series AS n,
                COUNTIF(anchor) OVER series = COUNTIF(NOT anchor) OVER series
                  AND MIN(multiplicity) OVER series=2 AND MAX(multiplicity) OVER series=2 AS same_clock,
                MAX(support) OVER (PARTITION BY session_id,recording_id,axis,t) AS direct,
                LAST_VALUE(IF(support IS NULL,NULL,STRUCT(t,support AS value)) IGNORE NULLS) OVER (
                    series ORDER BY t, anchor, ord ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS lo,
                FIRST_VALUE(IF(support IS NULL,NULL,STRUCT(t,support AS value)) IGNORE NULLS) OVER (
                    series ORDER BY t, anchor, ord ROWS BETWEEN CURRENT ROW AND UNBOUNDED FOLLOWING) AS hi
            FROM (SELECT *,COUNT(*) OVER (PARTITION BY session_id,recording_id,axis,t) AS multiplicity FROM clocks)
            WINDOW series AS (PARTITION BY session_id,recording_id,axis)
        ), aligned AS (
            SELECT *, CASE
                WHEN same_clock AND NOT STARTS_WITH(axis,'gps_') THEN direct
                WHEN src='imu_rotated' AND LEAST(t-lo.t,hi.t-t)>500 THEN NULL
                WHEN lo.t=t AND n>=2 THEN lo.value
                WHEN n>=2 THEN lo.value+(hi.value-lo.value)*SAFE_DIVIDE(t-lo.t,hi.t-lo.t)
            END AS y
            FROM bracketed WHERE anchor
        ), paired AS (
            SELECT session_id, lap_num, recording_id, t, ord, choice,src,rot,fallback,
                COALESCE(MAX(base),MAX(IF(axis='gps_lat_g',y,NULL))) AS ax,
                MAX(IF(axis!='gps_lat_g',y,NULL)) AS ay
            FROM aligned GROUP BY session_id,lap_num,recording_id,t,ord,choice,src,rot,fallback
        ), selected_motion AS (
            SELECT session_id, lap_num, t,
                IF(choice='I' AND src='imu_rotated',COS(rot)*ax-SIN(rot)*ay,ax) AS x,
                IF(choice='I' AND src='imu_rotated',SIN(rot)*ax+COS(rot)*ay,ay) AS y,
                CASE WHEN choice='D' THEN 'discard' WHEN choice='G' AND IFNULL(fallback,'')!='gps_channel' THEN 'position_required'
                  WHEN choice='I' AND src='imu_rotated' AND (rot IS NULL OR ABS(rot)>ACOS(-1)/3) THEN 'bad_angle'
                  ELSE 'valid' END AS decision,
                IFNULL(GREATEST(0,t-LAG(t) OVER(PARTITION BY session_id,lap_num ORDER BY t,ord)),0)/1000 AS dt
            FROM paired
        ), motion AS (
            SELECT session_id, lap_num,
                CASE WHEN COUNTIF(decision='discard')>0 THEN 'discard'
                    WHEN COUNTIF(decision!='valid')>0 THEN MIN(IF(decision!='valid',decision,NULL))
                    WHEN COUNT(*)<2 OR COUNT(x)=0 OR COUNT(y)=0 THEN 'missing'
                    ELSE 'valid' END AS motion_status,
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
                IF(motion_status='valid',peak,NULL) AS lat_g_peak, IF(motion_status='valid',braking,NULL) AS long_g_peak_brake,
                IF(motion_status='valid',xp+xn+yp+yn,NULL) AS heat_proxy,
                IF(motion_status='valid',xp+yn,NULL) AS heat_proxy_fl, IF(motion_status='valid',xn+yn,NULL) AS heat_proxy_fr,
                IF(motion_status='valid',xp+yp,NULL) AS heat_proxy_rl, IF(motion_status='valid',xn+yp,NULL) AS heat_proxy_rr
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
