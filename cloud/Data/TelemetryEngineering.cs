using System.Globalization;
using System.Text.Json;

namespace InfernoCloud.Data;

public partial record RaceSnapshot
{
    // Called only for approved windows, on the same scoped snapshot as the clocks.
    // Stable ordering keeps the revision independent of database row order.
    internal string Engineering(ReviewWindow window)
    {
        var run = Stints.Single(s => s.Id == window.StintId && s.CarId == window.CarId && s.SessionId == window.SessionId && s.DeletedAt == null);
        var session = Sessions.Single(s => s.Id == run.SessionId && s.DeletedAt == null);
        var setup = Versions.SingleOrDefault(v => v.Id == run.SetupVersionId && v.Id == window.SetupVersionId && v.CarId == run.CarId);
        var targets = from v in Values
                      where setup != null && v.SetupVersionId == setup.Id && v.TemplateId == setup.TemplateId
                      join f in Fields on (v.FieldId, v.TemplateId) equals (f.Id, f.TemplateId)
                      where f.Type is "number" or "choice" or "boolean"
                      orderby v.Id
                      select new
                      {
                          version = v.SetupVersionId,
                          key = f.Key,
                          position = v.Position,
                          target = v.NumberValue?.ToString(CultureInfo.InvariantCulture) ?? v.TextValue,
                          units = f.CanonicalUnit ?? f.CustomUnitLabel
                      };

        var replaced = Measurements.Where(m => m.SupersedesId != null)
            .Select(m => (m.GroupId, m.FieldId, m.Position, Id: m.SupersedesId!.Value)).ToHashSet();
        var live = (from g in Groups
                    where g.StintId == run.Id || (g.StintId == null && g.SessionId == session.Id)
                    join m in Measurements on (g.Id, g.TemplateId) equals (m.GroupId, m.TemplateId)
                    where !replaced.Contains((m.GroupId, m.FieldId, m.Position, m.Id))
                    join f in MeasurementFields on (m.FieldId, m.TemplateId) equals (f.Id, f.TemplateId)
                    where g.StintId == run.Id || f.Scope == "environment"
                    orderby g.Id, m.Id
                    select new
                    {
                        key = f.Key,
                        position = m.Position,
                        units = f.CustomUnitLabel ?? m.Unit,
                        reading = m.Value.ToString(CultureInfo.InvariantCulture),
                        environment = f.Scope == "environment",
                        direct = g.StintId != null,
                        at = DateTime.SpecifyKind(g.MeasuredAt, DateTimeKind.Utc),
                        @group = g.Id,
                        phase = g.Phase,
                        id = m.Id
                    }).ToArray();
        var conditions = live.Where(m => m.environment)
            .GroupBy(m => (m.key, m.position, m.units))
            .Select(group => group.OrderByDescending(m => m.direct)
                .ThenBy(m => (m.at - window.Start).Duration()).ThenBy(m => m.at).ThenBy(m => m.group).First())
            .ToArray();
        var checks = live.Where(m => m.direct || conditions.Contains(m));
        return JsonSerializer.Serialize(new
        {
            targets,
            checks,
            conditions,
            track = run.TrackCondition ?? session.TrackCondition,
            source = run.TrackCondition == null ? "session" : "stint"
        });
    }
}
