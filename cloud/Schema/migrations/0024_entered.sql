-- #438 F9. Current identity and version only. The values remain in their typed
-- source rows. Forget the id on deletion but keep the one-way key so an older
-- copy can never become current, even if that copy was still in flight.
create table team.entered_stamp (
    team_id uuid not null,
    id uuid not null default uuidv7(),
    kind text not null,
    row_key text not null,
    digest bytea,
    data_version bigint not null,
    changed_at timestamptz not null default clock_timestamp(),
    primary key (team_id, id),
    unique (team_id, kind, row_key),
    foreign key (team_id) references team.team (team_id) on delete cascade
);
