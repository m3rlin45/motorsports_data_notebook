using InfernoCloud.Data;

namespace InfernoCloud.Tests;

internal sealed class SheetSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var id = world.Upload;
        var next = Guid.CreateVersion7();
        var at = world.When;
        var newField = new NewSheetField(id, id, "x", "x", "x", 1, "x", "x", "x", "x", "x", "x", 1, 1, 1, [], [], null, null, null, 1);
        var setup_template = new SetupTemplate(id, "x", 1, "x", "x", null, null, null, 1);
        var setup_field = new SetupField(id, id, "x", "x", "x", 1, "x", "x", "x", "x", "x", "x", 1, 1, 1, Array.Empty<string>(), Array.Empty<string>(), null, null, null, 1);
        var measurement_template = new MeasurementTemplate(id, "x", 1, "x", "x", null, null, null, 1);
        var measurement_field = new MeasurementField(id, id, "x", "x", "x", 1, "x", "x", "x", "x", "x", "x", 1, 1, 1, Array.Empty<string>(), Array.Empty<string>(), null, null, null, 1);
        var setup_version = new SetupVersion(id, id, id, at, null, "x", null, null, null, null, 1);
        var setup_value = new SetupValue(id, id, id, id, "x", 1, null, null, null, null, 1);

        var note = new RunNote(id, null, null, id, null, null, "x", null, at, null, null, null, null, 1);
        var measurement_group = new MeasurementGroup(id, id, id, null, at, "x", null, null, null, null, 1);
        var measurement = new Reading(id, id, id, id, "x", 1, "x", null, null, null, null, 1);
        return
        [
            Reads(SheetSql.ReadSetupTemplate,None.Value,setup_template),
            Writes(SheetSql.AddSetupTemplate,setup_template with {Id=next,Version=2},1),
            Reads(SheetSql.ReadSetupField,None.Value,setup_field),
            Writes(SheetSql.AddSetupField,newField with {Id=next,Key="y"},1),
            Reads(SheetSql.ReadMeasurementTemplate,None.Value,measurement_template),
            Writes(SheetSql.AddMeasurementTemplate,measurement_template with {Id=next,Version=2},1),
            Reads(SheetSql.ReadMeasurementField,None.Value,measurement_field),
            Writes(SheetSql.AddMeasurementField,newField with {Id=next,Key="y"},1),
            Reads(SheetSql.ReadSetupVersion,None.Value,setup_version),
            Writes(SheetSql.AddSetupVersion,setup_version with {Id=next},1),
            Reads(SheetSql.ReadSetupValue,None.Value,setup_value),
            Writes(SheetSql.AddSetupValue,setup_value with {Id=next,Position="y"},1),


            Reads(SheetSql.ReadRunNote,None.Value,note),
            Writes(SheetSql.AddRunNote,note with {Id=next},1),
            Reads(SheetSql.ReadMeasurementGroup,None.Value,measurement_group),
            Writes(SheetSql.AddMeasurementGroup,measurement_group with {Id=next},1),
            Reads(SheetSql.ReadReading,None.Value,measurement),
            Writes(SheetSql.AddReading,measurement with {Id=next,SupersedesId=id},1),

            Reads(SheetSql.ReadSetupAssignment,None.Value,new SetupAssignment(id,id)),
            Writes(SheetSql.SetAssignment,new SetupAssignment(id,null),1),
            Writes(SheetSql.EditNote,new NoteEdit(id,1,"updated",null,world.OwnerPerson,at,null),1)
        ];
    }
}
