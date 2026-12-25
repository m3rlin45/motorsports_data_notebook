create table team.setup_template (
    team_id uuid not null,
    id uuid not null,
    template_key text not null,
    version integer not null,
    name text not null,
    description text,
    client_at timestamptz,
    client_clock_offset_ms bigint,
    entered_by uuid,
    row_version bigint not null,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    check (row_version > 0),
    unique (team_id, template_key, version)
);

create table team.setup_field (
    team_id uuid not null,
    id uuid not null,
    template_id uuid not null,
    key text not null,
    label_en text not null,
    section text not null,
    display_order integer not null,
    field_position text not null,
    type text not null,
    scope text not null,
    canonical_unit text,
    default_unit text,
    custom_unit_label text,
    minimum numeric,
    maximum numeric,
    step numeric,
    codes text[] not null,
    labels_en text[] not null,
    client_at timestamptz,
    client_clock_offset_ms bigint,
    entered_by uuid,
    row_version bigint not null,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    check (row_version > 0),
    foreign key (team_id, template_id) references team.setup_template (team_id, id) on delete cascade,
    unique (team_id, template_id, key),
    unique (team_id, template_id, id)
);

create table team.measurement_template (
    team_id uuid not null,
    id uuid not null,
    template_key text not null,
    version integer not null,
    name text not null,
    description text,
    client_at timestamptz,
    client_clock_offset_ms bigint,
    entered_by uuid,
    row_version bigint not null,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    check (row_version > 0),
    unique (team_id, template_key, version)
);

create table team.measurement_field (
    team_id uuid not null,
    id uuid not null,
    template_id uuid not null,
    key text not null,
    label_en text not null,
    section text not null,
    display_order integer not null,
    field_position text not null,
    type text not null,
    scope text not null,
    canonical_unit text,
    default_unit text,
    custom_unit_label text,
    minimum numeric,
    maximum numeric,
    step numeric,
    codes text[] not null,
    labels_en text[] not null,
    client_at timestamptz,
    client_clock_offset_ms bigint,
    entered_by uuid,
    row_version bigint not null,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    check (row_version > 0),
    foreign key (team_id, template_id) references team.measurement_template (team_id, id) on delete cascade,
    unique (team_id, template_id, key),
    unique (team_id, template_id, id)
);

create table team.setup_version (
    team_id uuid not null,
    id uuid not null,
    car_id uuid not null,
    template_id uuid not null,
    recorded_at timestamptz not null,
    author_id uuid,
    label text,
    forked_from_id uuid,
    client_at timestamptz,
    client_clock_offset_ms bigint,
    entered_by uuid,
    row_version bigint not null,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    check (row_version > 0),
    foreign key (team_id, car_id) references team.car (team_id, id) on delete cascade,
    foreign key (team_id, template_id) references team.setup_template (team_id, id) on delete restrict,
    foreign key (team_id, author_id) references team.person (team_id, id) on delete set null (author_id),
    unique (team_id, template_id, id),
    unique (team_id, car_id, id),
    foreign key (team_id, template_id, forked_from_id) references team.setup_version (team_id, template_id, id) on delete set null (forked_from_id),
    check (id <> forked_from_id)
);

create table team.setup_value (
    team_id uuid not null,
    id uuid not null,
    template_id uuid not null,
    setup_version_id uuid not null,
    field_id uuid not null,
    field_position text not null,
    number_value numeric,
    text_value text,
    client_at timestamptz,
    client_clock_offset_ms bigint,
    entered_by uuid,
    row_version bigint not null,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    check (row_version > 0),
    unique (team_id, setup_version_id, field_id, field_position),
    check (num_nonnulls(number_value, text_value) = 1),
    foreign key (team_id, template_id, field_id) references team.setup_field (team_id, template_id, id) on delete restrict,
    foreign key (team_id, template_id, setup_version_id) references team.setup_version (team_id, template_id, id) on delete cascade
);

create table team.note (
    team_id uuid not null,
    id uuid not null,
    event_id uuid,
    session_id uuid,
    stint_id uuid,
    car_id uuid,
    setup_version_id uuid,
    body text not null,
    author_id uuid,
    recorded_at timestamptz,
    deleted_at timestamptz,
    client_at timestamptz,
    client_clock_offset_ms bigint,
    entered_by uuid,
    row_version bigint not null,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    check (row_version > 0),
    foreign key (team_id, event_id) references team.event (team_id, id) on delete cascade,
    foreign key (team_id, session_id) references team.session (team_id, id) on delete cascade,
    foreign key (team_id, stint_id) references team.stint (team_id, id) on delete cascade,
    foreign key (team_id, car_id) references team.car (team_id, id) on delete cascade,
    foreign key (team_id, setup_version_id) references team.setup_version (team_id, id) on delete cascade,
    foreign key (team_id, author_id) references team.person (team_id, id) on delete set null (author_id),
    check (num_nonnulls(event_id, session_id, stint_id, car_id, setup_version_id) = 1)
);

create table team.measurement_group (
    team_id uuid not null,
    id uuid not null,
    template_id uuid not null,
    stint_id uuid,
    session_id uuid,
    measured_at timestamptz not null,
    phase text,
    author_id uuid,
    client_at timestamptz,
    client_clock_offset_ms bigint,
    entered_by uuid,
    row_version bigint not null,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    check (row_version > 0),
    foreign key (team_id, template_id) references team.measurement_template (team_id, id) on delete restrict,
    foreign key (team_id, stint_id) references team.stint (team_id, id) on delete cascade,
    foreign key (team_id, session_id) references team.session (team_id, id) on delete cascade,
    foreign key (team_id, author_id) references team.person (team_id, id) on delete set null (author_id),
    unique (team_id, template_id, id),
    check (num_nonnulls(stint_id, session_id) = 1)
);

create table team.measurement (
    team_id uuid not null,
    id uuid not null,
    group_id uuid not null,
    template_id uuid not null,
    field_id uuid not null,
    field_position text not null,
    value numeric not null,
    unit text not null,
    supersedes_id uuid,
    client_at timestamptz,
    client_clock_offset_ms bigint,
    entered_by uuid,
    row_version bigint not null,
    received_at timestamptz not null default now(),
    primary key (team_id, id),
    foreign key (team_id) references team.team (team_id) on delete cascade,
    foreign key (team_id, entered_by) references team.person (team_id, id) on delete set null (entered_by),
    check (row_version > 0),
    unique (team_id, group_id, field_id, field_position, id),
    unique (team_id, supersedes_id),
    foreign key (team_id, group_id, field_id, field_position, supersedes_id) references team.measurement (team_id, group_id, field_id, field_position, id) on delete cascade,
    foreign key (team_id, template_id, field_id) references team.measurement_field (team_id, template_id, id) on delete restrict,
    foreign key (team_id, template_id, group_id) references team.measurement_group (team_id, template_id, id) on delete cascade
);

create unique index measurement_root on team.measurement (team_id, group_id, field_id, field_position) where supersedes_id is null;
create index setup_history on team.setup_version (team_id, car_id, recorded_at);
create index setup_parent on team.setup_version (team_id, template_id, forked_from_id);
-- An edit can replace the car and assignment together in the same request. A car
-- purge nulls car_id via 0021. Keep a separate reference for that purge path.
-- additive gate: team.stint.stint_setup_car: The previous writer omits setup_version_id, leaving the composite reference null.
-- additive gate: team.stint.stint_setup_version: No preexisting row or previous insert names a setup version.
-- additive gate: team.stint.stint_setup_requires_car: The previous release inserts only unassigned stints with a null setup_version_id.
alter table team.stint
    add column setup_version_id uuid,
    add constraint stint_setup_requires_car check (setup_version_id is null or car_id is not null),
    add constraint stint_setup_car foreign key (team_id, car_id, setup_version_id)
        references team.setup_version (team_id, car_id, id) deferrable initially deferred,
    add constraint stint_setup_version foreign key (team_id, setup_version_id)
        references team.setup_version (team_id, id) on delete set null (setup_version_id);
create index setup_assigned on team.stint (team_id, car_id, setup_version_id);
create index stint_observation on team.measurement_group (team_id, stint_id, measured_at);
create index session_observation on team.measurement_group (team_id, session_id, measured_at);
create index note_event on team.note (team_id, event_id) where deleted_at is null;
create index note_session on team.note (team_id, session_id) where deleted_at is null;
create index note_stint on team.note (team_id, stint_id) where deleted_at is null;
create index note_car on team.note (team_id, car_id) where deleted_at is null;
create index note_setup_version on team.note (team_id, setup_version_id) where deleted_at is null;
