-- The web role can already lock the anchor. One monotone version per team and
-- a receipt per successful operation cover edits to all race-day tables.
alter table team.team add column data_version bigint not null default 0;
alter table team.person add column row_version bigint not null default 1;

create table team.car (
    team_id uuid not null,
    id uuid not null,
    name text not null,
    manufacturer text,
    model text,
    model_year integer,
    chassis_number text,
    retired_at timestamptz,
    deleted_at timestamptz,
    row_version bigint not null,
    constraint car_name check (name = btrim(name) and name ~ '[^[:space:]]'),
    received_at timestamptz not null default now(),
    constraint car_pkey primary key (team_id, id),
    constraint car_team_fkey foreign key (team_id) references team.team (team_id) on delete cascade,
    constraint car_version check (row_version > 0)
);

create table team.event (
    team_id uuid not null,
    id uuid not null,
    name text not null,
    kind text not null,
    time_zone text not null,
    venue text,
    starts_on date not null,
    ends_on date not null,
    deleted_at timestamptz,
    row_version bigint not null,
    source text not null default 'manual',
    received_at timestamptz not null default now(),
    constraint event_pkey primary key (team_id, id),
    constraint event_team_fkey foreign key (team_id) references team.team (team_id) on delete cascade,
    constraint event_version check (row_version > 0),
    constraint event_dates check (starts_on <= ends_on)
);

create table team.session (
    team_id uuid not null,
    id uuid not null,
    event_id uuid not null,
    name text not null,
    kind text not null,
    ord integer not null,
    venue_day date,
    track_condition text,
    planned_start timestamptz,
    planned_end timestamptz,
    actual_start timestamptz,
    actual_end timestamptz,
    deleted_at timestamptz,
    row_version bigint not null,
    source text not null default 'manual',
    received_at timestamptz not null default now(),
    constraint session_pkey primary key (team_id, id),
    constraint session_team_fkey foreign key (team_id) references team.team (team_id) on delete cascade,
    constraint session_version check (row_version > 0),
    constraint session_event_fkey foreign key (team_id, event_id) references team.event (team_id, id) on delete cascade,
    constraint session_plan check (planned_start < planned_end),
    constraint session_actual check (actual_start < actual_end)
);

create table team.stint (
    team_id uuid not null,
    id uuid not null,
    session_id uuid not null,
    ord integer not null,
    state text not null,
    car_id uuid,
    driver_id uuid,
    planned_start timestamptz,
    planned_end timestamptz,
    pit_out_at timestamptz,
    pit_in_at timestamptz,
    track_condition text,
    deleted_at timestamptz,
    row_version bigint not null,
    source text not null default 'manual',
    received_at timestamptz not null default now(),
    constraint stint_pkey primary key (team_id, id),
    constraint stint_team_fkey foreign key (team_id) references team.team (team_id) on delete cascade,
    constraint stint_version check (row_version > 0),
    constraint stint_session_fkey foreign key (team_id, session_id) references team.session (team_id, id) on delete cascade,
    constraint stint_car_fkey foreign key (team_id, car_id) references team.car (team_id, id) on delete set null (car_id),
    constraint stint_person_fkey foreign key (team_id, driver_id) references team.person (team_id, id) on delete set null (driver_id),
    constraint stint_plan check (planned_start < planned_end),
    constraint stint_actual check (pit_out_at < pit_in_at),
    constraint stint_state check (state in ('planned','driven','cancelled')));


-- No user account reference. Rules disappear with the membership. A scoped
-- membership with zero matching rules remains closed.
create table team.race_scope (
    team_id uuid not null,
    id uuid not null default uuidv7(),
    member_id uuid not null,
    car_id uuid,
    event_id uuid,
    expires_at timestamptz,
    constraint race_scope_pkey primary key (team_id, id),
    constraint race_scope_team_fkey foreign key (team_id) references team.team (team_id) on delete cascade,
    constraint race_scope_member_fkey foreign key (team_id, member_id) references team.membership (team_id, id) on delete cascade,
    constraint race_scope_car_fkey foreign key (team_id, car_id) references team.car (team_id, id) on delete cascade,
    constraint race_scope_event_fkey foreign key (team_id, event_id) references team.event (team_id, id) on delete cascade,
    constraint race_scope_limit check (car_id is not null or event_id is not null)
);

-- Keep deduplication independent of content and its deletion lifecycle.
create table team.race_receipt (
    team_id uuid not null,
    id uuid not null,
    membership_id uuid not null,
    author uuid,
    subject uuid not null,
    kind text not null,
    digest text not null,
    status text not null default 'stored',
    client_at timestamptz,
    client_clock_offset_ms bigint,
    received_at timestamptz not null default now(),
    data_version bigint not null,
    constraint race_receipt_pkey primary key (team_id, id),
    constraint race_receipt_team_fkey foreign key (team_id) references team.team (team_id) on delete cascade,
    constraint race_receipt_author_fkey foreign key (team_id, author) references team.person (team_id, id) on delete set null (author)
);

create index car_team_name on team.car (team_id, lower(name), id);
create index event_dates_by_team on team.event (team_id, starts_on);
create index session_by_event on team.session (team_id, event_id, ord, id);
create index stint_by_session on team.stint (team_id, session_id, ord, id);
create index stint_by_car on team.stint (team_id, car_id, pit_out_at);
create index scope_by_member on team.race_scope (team_id, member_id);
create index receipt_by_subject on team.race_receipt (team_id, subject, data_version);
