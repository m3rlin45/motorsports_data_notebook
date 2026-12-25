namespace InfernoCloud.Data;

public sealed record SetupTemplate(
    Guid Id,
    string TemplateKey,
    int Version,
    string Name,
    string? Description,
    DateTime? ClientAt,
    long? ClientClockOffsetMs,
    Guid? EnteredBy,
    long RowVersion
);

public sealed partial record SetupField(
    Guid Id,
    Guid TemplateId,
    string Key,
    string LabelEn,
    string Section,
    int DisplayOrder,
    string Position,
    string Type,
    string Scope,
    string? CanonicalUnit,
    string? DefaultUnit,
    string? CustomUnitLabel,
    decimal? Minimum,
    decimal? Maximum,
    decimal? Step,
    Array Codes,
    Array LabelsEn,
    DateTime? ClientAt,
    long? ClientClockOffsetMs,
    Guid? EnteredBy,
    long RowVersion
);

public sealed record MeasurementTemplate(
    Guid Id,
    string TemplateKey,
    int Version,
    string Name,
    string? Description,
    DateTime? ClientAt,
    long? ClientClockOffsetMs,
    Guid? EnteredBy,
    long RowVersion
);

public sealed partial record MeasurementField(
    Guid Id,
    Guid TemplateId,
    string Key,
    string LabelEn,
    string Section,
    int DisplayOrder,
    string Position,
    string Type,
    string Scope,
    string? CanonicalUnit,
    string? DefaultUnit,
    string? CustomUnitLabel,
    decimal? Minimum,
    decimal? Maximum,
    decimal? Step,
    Array Codes,
    Array LabelsEn,
    DateTime? ClientAt,
    long? ClientClockOffsetMs,
    Guid? EnteredBy,
    long RowVersion
);

public sealed record SetupVersion(
    Guid Id,
    Guid CarId,
    Guid TemplateId,
    DateTime RecordedAt,
    Guid? AuthorId,
    string? Label,
    Guid? ForkedFromId,
    DateTime? ClientAt,
    long? ClientClockOffsetMs,
    Guid? EnteredBy,
    long RowVersion
);

public sealed record SetupValue(
    Guid Id,
    Guid TemplateId,
    Guid SetupVersionId,
    Guid FieldId,
    string Position,
    decimal? NumberValue,
    string? TextValue,
    DateTime? ClientAt,
    long? ClientClockOffsetMs,
    Guid? EnteredBy,
    long RowVersion
);

public sealed record SetupAssignment(Guid Id, Guid? SetupVersionId);

public sealed record RunNote(
    Guid Id,
    Guid? EventId,
    Guid? SessionId,
    Guid? StintId,
    Guid? CarId,
    Guid? SetupVersionId,
    string Body,
    Guid? AuthorId,
    DateTime? RecordedAt,
    DateTime? DeletedAt,
    DateTime? ClientAt,
    long? ClientClockOffsetMs,
    Guid? EnteredBy,
    long RowVersion
);

public sealed record MeasurementGroup(
    Guid Id,
    Guid TemplateId,
    Guid? StintId,
    Guid? SessionId,
    DateTime MeasuredAt,
    string? Phase,
    Guid? AuthorId,
    DateTime? ClientAt,
    long? ClientClockOffsetMs,
    Guid? EnteredBy,
    long RowVersion
);

public sealed record Reading(
    Guid Id,
    Guid GroupId,
    Guid TemplateId,
    Guid FieldId,
    string Position,
    decimal Value,
    string Unit,
    Guid? SupersedesId,
    DateTime? ClientAt,
    long? ClientClockOffsetMs,
    Guid? EnteredBy,
    long RowVersion
);

public sealed record NoteEdit(Guid Id, long Expected, string Body, DateTime? DeletedAt, Guid EnteredBy, DateTime? ClientAt, long? ClientClockOffsetMs);


public sealed record NewSheetField(
    Guid Id,
    Guid TemplateId,
    string Key,
    string LabelEn,
    string Section,
    int DisplayOrder,
    string Position,
    string Type,
    string Scope,
    string? CanonicalUnit,
    string? DefaultUnit,
    string? CustomUnitLabel,
    decimal? Minimum,
    decimal? Maximum,
    decimal? Step,
    string[] Codes,
    string[] LabelsEn,
    DateTime? ClientAt,
    long? ClientClockOffsetMs,
    Guid? EnteredBy,
    long RowVersion
);

public static class SheetSql
{
    public static readonly Statement<None, SetupTemplate> ReadSetupTemplate = Statement<None, SetupTemplate>.Of(
        """
        select id, template_key, version, name, description, client_at, client_clock_offset_ms, entered_by, row_version
        from team.setup_template where team_id = @team
        """
    );

    public static readonly Statement<SetupTemplate, None> AddSetupTemplate = Statement<SetupTemplate, None>.Of(
        """
        insert into team.setup_template (team_id, id, template_key, version, name, description, client_at, client_clock_offset_ms, entered_by, row_version)
        values (@team, @Id, @TemplateKey, @Version, @Name, @Description, @ClientAt, @ClientClockOffsetMs, @EnteredBy, @RowVersion)
        """
    );

    public static readonly Statement<None, SetupField> ReadSetupField = Statement<None, SetupField>.Of(
        """
        select id, template_id, key, label_en, section, display_order, field_position as position, type, scope, canonical_unit, default_unit, custom_unit_label, minimum, maximum, step, codes, labels_en, client_at, client_clock_offset_ms, entered_by, row_version
        from team.setup_field where team_id = @team
        """
    );

    public static readonly Statement<NewSheetField, None> AddSetupField = Statement<NewSheetField, None>.Of(
        """
        insert into team.setup_field (team_id, id, template_id, key, label_en, section, display_order, field_position, type, scope, canonical_unit, default_unit, custom_unit_label, minimum, maximum, step, codes, labels_en, client_at, client_clock_offset_ms, entered_by, row_version)
        values (@team, @Id, @TemplateId, @Key, @LabelEn, @Section, @DisplayOrder, @Position, @Type, @Scope, @CanonicalUnit, @DefaultUnit, @CustomUnitLabel, @Minimum, @Maximum, @Step, @Codes, @LabelsEn, @ClientAt, @ClientClockOffsetMs, @EnteredBy, @RowVersion)
        """
    );

    public static readonly Statement<None, MeasurementTemplate> ReadMeasurementTemplate = Statement<None, MeasurementTemplate>.Of(
        """
        select id, template_key, version, name, description, client_at, client_clock_offset_ms, entered_by, row_version
        from team.measurement_template where team_id = @team
        """
    );

    public static readonly Statement<MeasurementTemplate, None> AddMeasurementTemplate = Statement<MeasurementTemplate, None>.Of(
        """
        insert into team.measurement_template (team_id, id, template_key, version, name, description, client_at, client_clock_offset_ms, entered_by, row_version)
        values (@team, @Id, @TemplateKey, @Version, @Name, @Description, @ClientAt, @ClientClockOffsetMs, @EnteredBy, @RowVersion)
        """
    );

    public static readonly Statement<None, MeasurementField> ReadMeasurementField = Statement<None, MeasurementField>.Of(
        """
        select id, template_id, key, label_en, section, display_order, field_position as position, type, scope, canonical_unit, default_unit, custom_unit_label, minimum, maximum, step, codes, labels_en, client_at, client_clock_offset_ms, entered_by, row_version
        from team.measurement_field where team_id = @team
        """
    );

    public static readonly Statement<NewSheetField, None> AddMeasurementField = Statement<NewSheetField, None>.Of(
        """
        insert into team.measurement_field (team_id, id, template_id, key, label_en, section, display_order, field_position, type, scope, canonical_unit, default_unit, custom_unit_label, minimum, maximum, step, codes, labels_en, client_at, client_clock_offset_ms, entered_by, row_version)
        values (@team, @Id, @TemplateId, @Key, @LabelEn, @Section, @DisplayOrder, @Position, @Type, @Scope, @CanonicalUnit, @DefaultUnit, @CustomUnitLabel, @Minimum, @Maximum, @Step, @Codes, @LabelsEn, @ClientAt, @ClientClockOffsetMs, @EnteredBy, @RowVersion)
        """
    );

    public static readonly Statement<None, SetupVersion> ReadSetupVersion = Statement<None, SetupVersion>.Of(
        """
        select id, car_id, template_id, recorded_at, author_id, label, forked_from_id, client_at, client_clock_offset_ms, entered_by, row_version
        from team.setup_version where team_id = @team
        """
    );

    public static readonly Statement<SetupVersion, None> AddSetupVersion = Statement<SetupVersion, None>.Of(
        """
        insert into team.setup_version (team_id, id, car_id, template_id, recorded_at, author_id, label, forked_from_id, client_at, client_clock_offset_ms, entered_by, row_version)
        values (@team, @Id, @CarId, @TemplateId, @RecordedAt, @AuthorId, @Label, @ForkedFromId, @ClientAt, @ClientClockOffsetMs, @EnteredBy, @RowVersion)
        """
    );

    public static readonly Statement<None, SetupValue> ReadSetupValue = Statement<None, SetupValue>.Of(
        """
        select id, template_id, setup_version_id, field_id, field_position as position, number_value, text_value, client_at, client_clock_offset_ms, entered_by, row_version
        from team.setup_value where team_id = @team
        """
    );

    public static readonly Statement<SetupValue, None> AddSetupValue = Statement<SetupValue, None>.Of(
        """
        insert into team.setup_value (team_id, id, template_id, setup_version_id, field_id, field_position, number_value, text_value, client_at, client_clock_offset_ms, entered_by, row_version)
        values (@team, @Id, @TemplateId, @SetupVersionId, @FieldId, @Position, @NumberValue, @TextValue, @ClientAt, @ClientClockOffsetMs, @EnteredBy, @RowVersion)
        """
    );

    public static readonly Statement<None, SetupAssignment> ReadSetupAssignment = Statement<None, SetupAssignment>.Of(
        "select id, setup_version_id from team.stint where team_id = @team and setup_version_id is not null"
    );

    public static readonly Statement<SetupAssignment, None> SetAssignment = Statement<SetupAssignment, None>.Of(
        "update team.stint set setup_version_id = @SetupVersionId where team_id = @team and id = @Id"
    );

    public static readonly Statement<None, RunNote> ReadRunNote = Statement<None, RunNote>.Of(
        """
        select id, event_id, session_id, stint_id, car_id, setup_version_id, body, author_id, recorded_at, deleted_at, client_at, client_clock_offset_ms, entered_by, row_version
        from team.note where team_id = @team
        """
    );

    public static readonly Statement<RunNote, None> AddRunNote = Statement<RunNote, None>.Of(
        """
        insert into team.note (team_id, id, event_id, session_id, stint_id, car_id, setup_version_id, body, author_id, recorded_at, deleted_at, client_at, client_clock_offset_ms, entered_by, row_version)
        values (@team, @Id, @EventId, @SessionId, @StintId, @CarId, @SetupVersionId, @Body, @AuthorId, @RecordedAt, @DeletedAt, @ClientAt, @ClientClockOffsetMs, @EnteredBy, @RowVersion)
        """
    );

    public static readonly Statement<None, MeasurementGroup> ReadMeasurementGroup = Statement<None, MeasurementGroup>.Of(
        """
        select id, template_id, stint_id, session_id, measured_at, phase, author_id, client_at, client_clock_offset_ms, entered_by, row_version
        from team.measurement_group where team_id = @team
        """
    );

    public static readonly Statement<MeasurementGroup, None> AddMeasurementGroup = Statement<MeasurementGroup, None>.Of(
        """
        insert into team.measurement_group (team_id, id, template_id, stint_id, session_id, measured_at, phase, author_id, client_at, client_clock_offset_ms, entered_by, row_version)
        values (@team, @Id, @TemplateId, @StintId, @SessionId, @MeasuredAt, @Phase, @AuthorId, @ClientAt, @ClientClockOffsetMs, @EnteredBy, @RowVersion)
        """
    );

    public static readonly Statement<None, Reading> ReadReading = Statement<None, Reading>.Of(
        """
        select id, group_id, template_id, field_id, field_position as position, value, unit, supersedes_id, client_at, client_clock_offset_ms, entered_by, row_version
        from team.measurement where team_id = @team
        """
    );

    public static readonly Statement<Reading, None> AddReading = Statement<Reading, None>.Of(
        """
        insert into team.measurement (team_id, id, group_id, template_id, field_id, field_position, value, unit, supersedes_id, client_at, client_clock_offset_ms, entered_by, row_version)
        values (@team, @Id, @GroupId, @TemplateId, @FieldId, @Position, @Value, @Unit, @SupersedesId, @ClientAt, @ClientClockOffsetMs, @EnteredBy, @RowVersion)
        """
    );

    public static readonly Statement<NoteEdit, None> EditNote = Statement<NoteEdit, None>.Of(
        """
        update team.note set body = @Body, deleted_at = @DeletedAt, row_version = row_version + 1,
            entered_by = @EnteredBy, received_at = now(), client_at = @ClientAt, client_clock_offset_ms = @ClientClockOffsetMs
        where team_id = @team and id = @Id and row_version = @Expected
        """
    );

}
