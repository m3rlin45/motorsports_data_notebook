-- The parser forwards channel identity and units, never sample data.
alter table team.recording add column channel_names text[] not null default '{}',
    add column channel_units text[] not null default '{}';

create table team.logger (
    team_id uuid not null,
    id uuid not null,
    serial text not null,
    entered_by uuid,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    unique (team_id, serial)
);

create table team.channel_profile (
    team_id uuid not null,
    id uuid not null,
    name text not null,
    entered_by uuid,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by)
);

create table team.channel_profile_version (
    team_id uuid not null,
    id uuid not null,
    profile_id uuid not null,
    revision integer not null,
    entered_by uuid,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, profile_id) references team.channel_profile (team_id, id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    unique (team_id, profile_id, revision)
);

create table team.channel_preference (
    team_id uuid not null,
    id uuid not null,
    version_id uuid not null,
    standard text not null,
    source_name text not null,
    unit text not null,
    entered_by uuid,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, version_id) references team.channel_profile_version (team_id, id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    unique (team_id, version_id, standard)
);

create table team.car_profile (
    team_id uuid not null,
    id uuid not null,
    car_id uuid not null,
    profile_id uuid,
    revision bigint not null,
    entered_by uuid,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, car_id) references team.car (team_id, id) on delete cascade,
    foreign key (team_id, profile_id) references team.channel_profile (team_id, id) on delete set null (profile_id),
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    unique (team_id, car_id, revision)
);

create table team.recording_mapping (
    team_id uuid not null,
    id uuid not null,
    recording_id uuid not null,
    version_id uuid,
    revision bigint not null,
    entered_by uuid,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, recording_id) references team.recording (team_id, id) on delete cascade,
    foreign key (team_id, version_id) references team.channel_profile_version (team_id, id) on delete set null (version_id),
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    unique (team_id, recording_id, revision)
);

create table team.recording_channel_override (
    team_id uuid not null,
    id uuid not null,
    recording_id uuid not null,
    standard text not null,
    raw_name text not null,
    revision bigint not null,
    entered_by uuid,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, recording_id) references team.recording (team_id, id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    unique (team_id, recording_id, standard, revision)
);

create table team.recording_clock_correction (
    team_id uuid not null,
    id uuid not null,
    recording_id uuid not null,
    offset_ms bigint not null,
    revision bigint not null,
    explanation text not null,
    entered_by uuid,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, recording_id) references team.recording (team_id, id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    unique (team_id, recording_id, revision), check (offset_ms between -315576000000 and 315576000000)
);

create table team.stint_logger (
    team_id uuid not null,
    id uuid not null,
    stint_id uuid not null,
    car_id uuid not null,
    logger_id uuid not null,
    revision bigint not null,
    entered_by uuid,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, stint_id) references team.stint (team_id, id) on delete cascade,
    foreign key (team_id, car_id) references team.car (team_id, id) on delete cascade,
    foreign key (team_id, logger_id) references team.logger (team_id, id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    unique (team_id, stint_id, revision)
);

create table team.pit_period (
    team_id uuid not null,
    id uuid not null,
    period_key text not null,
    entered_by uuid,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    unique (team_id, period_key)
);

create table team.pit_fragment (
    team_id uuid not null,
    id uuid not null,
    period_id uuid not null,
    recording_id uuid not null,
    revision bigint not null,
    start_ms bigint not null,
    end_ms bigint not null,
    entered_by uuid,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, period_id) references team.pit_period (team_id, id) on delete cascade,
    foreign key (team_id, recording_id) references team.recording (team_id, id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    unique (team_id, period_id, recording_id, revision), check (start_ms >= 0 and start_ms < end_ms)
);

create table team.pit_review (
    team_id uuid not null,
    id uuid not null,
    period_id uuid not null,
    revision bigint not null,
    decision text not null,
    stint_id uuid,
    car_id uuid,
    logger_id uuid,
    reviewed_set text not null,
    explanation text not null,
    entered_by uuid,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, period_id) references team.pit_period (team_id, id) on delete cascade,
    foreign key (team_id, stint_id) references team.stint (team_id, id) on delete set null (stint_id),
    foreign key (team_id, car_id) references team.car (team_id, id) on delete set null (car_id),
    foreign key (team_id, logger_id) references team.logger (team_id, id) on delete set null (logger_id),
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    unique (team_id, period_id, revision), check (decision in ('held','accepted','retired'))
);

create table team.pit_approval (
    team_id uuid not null,
    id uuid not null,
    review_id uuid not null,
    fragment_id uuid not null,
    clock_revision bigint not null,
    entered_by uuid,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, review_id) references team.pit_review (team_id, id) on delete cascade,
    foreign key (team_id, fragment_id) references team.pit_fragment (team_id, id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    unique (team_id, review_id, fragment_id)
);

create index pit_fragment_recording on team.pit_fragment (team_id, recording_id);
create index pit_review_stint on team.pit_review (team_id, stint_id);
create index stint_logger_car on team.stint_logger (team_id, car_id, logger_id);
