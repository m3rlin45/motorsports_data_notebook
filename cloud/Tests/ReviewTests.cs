using System.Text.Json;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class ReviewTests(TestCluster cluster)
{
    [Fact]
    public async Task ManualAcceptanceCombinesSourcesAndProtectsAChangedClock()
    {
        var cancel = TestContext.Current.CancellationToken;
        await World.DeployAsync(cluster, cancel);
        var team = await World.MakeTeamAsync(cluster, "match", cancel);
        await using var db = cluster.Service(TestCluster.Logins.Server);

        async Task<T> InTeam<T>(Func<RaceStore, Task<T>> work)
        {
            var request = await new TeamDatabase(db).InRequestAsync(team.Hash, r => work(new RaceStore(r)), cancel);
            return Assert.IsType<Entry<T>.Admitted>(request).Answer;
        }
        async Task<RaceSnapshot> Read() => Assert.IsType<RaceSnapshot>(await InTeam(s => s.ReadAsync()));
        var identity = await Read();
        RaceWrite Write(string kind, Guid id, object data, long? expected = null) => new(team.Team, team.Person, identity.MembershipId, Guid.NewGuid(), kind, id, JsonSerializer.SerializeToElement(data), expected);
        Task<string> Submit(RaceWrite w) => InTeam(s => s.WriteAsync(w));
        async Task Save(string kind, Guid id, object data, long? expected = null) => Assert.Equal("stored", await Submit(Write(kind, id, data, expected)));

        async Task<ReviewData> View() => Assert.IsType<ReviewData>((await Read()).Review);

        async Task<Guid> File(char stamp, DateTime zero, string serial)
        {
            var id = Guid.NewGuid();
            await using var hand = cluster.AsSuperuser();
            await hand.RunAsync(
                """
                insert into team.raw_file (team_id, id, sha256, size, name, person_id, created_at, expires_at, state, stored_at)
                values (@team, @id, repeat(@digest, 64), 10, 'session.xrk', @person, now(), now() + interval '24 hours', 'stored', now());
                insert into team.recording (team_id,id,fingerprint,device_serial,t0_utc,clock_source,duration_ms,samples,channel_names,channel_units)
                values (@team,@id,repeat(@digest,64),@serial,@at,'gps',900000,200,array['left','right'],array['psi','bar']);
                insert into team.recording_source (team_id,id,raw_file_id,ord,recording_id,vehicle)
                values (@team,@id,@id,0,@id,'Roadster');
                """, cancel, ("team", team.Team), ("id", id), ("digest", stamp.ToString()), ("person", team.Person), ("serial", serial), ("at", zero));
            return id;
        }

        // Noon at the venue is 03:00 UTC. Plant the import before anyone
        // registers a car or creates a plan, using the shared logger.
        var noon = new DateTime(2026, 1, 1, 3, 0, 0, DateTimeKind.Utc);
        var continuous = await File('d', noon.AddMinutes(-5), "L7");
        var unplanned = await Read();
        Assert.Contains(unplanned.Review!.Recordings, r => r.Id == continuous);
        Assert.Empty(unplanned.Cars);
        Assert.Empty(unplanned.Events);
        Assert.Empty(unplanned.Sessions);
        Assert.Empty(unplanned.Stints);
        Assert.Empty(unplanned.Review.Windows);

        var at = new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc);
        var carId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        await Save("car", carId, new { name = "Roadster" });
        await Save("event", eventId, new { name = "Test", kind = "test", timeZone = "Asia/Tokyo", startsOn = "2026-01-01", endsOn = "2026-01-02" });
        await Save("session", sessionId, new { eventId, name = "Practice", kind = "practice", ord = 1 });
        var run = Guid.NewGuid();
        await Save("stint", run, new { sessionId, carId, ord = 1, state = "planned", plannedStart = at, plannedEnd = at.AddMinutes(15) });
        var one = await File('a', at, "L7");
        var two = await File('b', at.AddMinutes(4), "L7");
        Assert.Empty((await View()).Windows);
        var period = Guid.NewGuid();
        // Execute F9's allowlisted PostgreSQL join against the real recording
        // fixture, before any Parquet or BigQuery destinations are provisioned.
        var observation = Write("review.observe", period, new { recordingId = one, key = "P1", startMs = 0, endMs = 240000 });
        var batch = await InTeam(async store =>
        {
            Assert.Equal("stored", await store.WriteAsync(observation));
            return store.Entered;
        });
        using var rows = JsonDocument.Parse(batch);
        var fragment = Assert.Single(rows.RootElement.EnumerateArray(), x => x.GetProperty("kind").GetString() == "pit_fragment");
        using var fact = JsonDocument.Parse(fragment.GetProperty("payload").GetString()!);
        Assert.Equal(at, fact.RootElement.GetProperty("t0_utc").GetDateTimeOffset().UtcDateTime);
        Assert.Equal("L7", fact.RootElement.GetProperty("device_serial").GetString());
        Assert.Equal(one, fact.RootElement.GetProperty("recording_id").GetGuid());

        object Place(ReviewData d) => new { digest = d.Digest, decision = "accepted", stintId = run, carId, explanation = "Crew sheet" };
        var prior = Write("review.decide", period, Place(await View()));
        await Save("review.observe", period, new { recordingId = two, key = "P1", startMs = 0, endMs = 300000 });
        Assert.Equal("conflict", await Submit(prior));
        var combined = await View();
        Assert.Single(combined.Proposals);
        Assert.Empty(combined.Windows);
        var correct = Write("review.decide", period, Place(combined));
        Assert.Equal("stored", await Submit(correct));
        Assert.Equal("stored", await Submit(correct));
        var approved = await View();
        Assert.Equal(2, approved.Windows.Count);
        Assert.False(approved.Windows.Single(x => x.RecordingId == one).Includes(240000));
        Assert.True(approved.Windows.Single(x => x.RecordingId == two).Includes(0));
        var third = await File('c', at, "L9");
        await Save("review.observe", period, new { recordingId = third, key = "P1", startMs = 0, endMs = 9000 });
        var changed = await View();
        Assert.True(Assert.Single(changed.Proposals).Disputed);
        Assert.Equal(2, changed.Windows.Count);
        Assert.Equal("invalid", await Submit(Write("review.decide", period, Place(changed), 1)));
        await Save("review.clock", one, new { offsetMs = 2000, explanation = "GPS fix" });
        await Save("review.clock", one, new { offsetMs = 3000, explanation = "Reference clock" }, 1);
        var moved = await View();
        Assert.Equal(2, moved.Clocks.Count);
        Assert.Equal(at.AddSeconds(3), moved.At(moved.Recordings.Single(r => r.Id == one), 0));
        Assert.Equal(two, Assert.Single(moved.Windows).RecordingId);
        var version = Guid.NewGuid();
        await Save("review.profile", version, new { name = "Brakes", bindings = new[] { new { standard = "pressure", sourceName = "left", unit = "kPa" } } });
        await Save("review.pin", one, new { versionId = version }, 1);
        var resolved = Assert.Single((await View()).Bindings);
        Assert.InRange(resolved.Convert(1), 6.89m, 6.90m);
        await Save("review.override", one, new { standard = "pressure", rawName = "right" });
        Assert.Equal(100m, Assert.Single((await View()).Bindings).Convert(1));

        // A claim is visible for review before both Parquets are published.
        Assert.Empty((await InTeam(s => s.WindowsAsync()))!);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("update team.raw_file set import_state='loaded', import_at=now() where team_id=@team",
                cancel, ("team", team.Team));
            await hand.RunAsync("update team.recording set removed_at=now() where team_id=@team and id=@id",
                cancel, ("team", team.Team), ("id", two));
            Assert.Empty((await InTeam(s => s.WindowsAsync()))!);
            await hand.RunAsync("update team.recording set removed_at=null where team_id=@team and id=@id",
                cancel, ("team", team.Team), ("id", two));
        }

        // Profile pins and local choices take effect without a reimport.
        await Save("review.pin", two, new { versionId = version }, 1);
        var bound = Assert.Single((await InTeam(s => s.WindowsAsync()))!);
        Assert.Contains("left", bound.bindings);
        Assert.Contains("6.894757293168", bound.bindings);
        await Save("review.override", two, new { standard = "pressure", rawName = "right" });
        var changedBinding = Assert.Single((await InTeam(s => s.WindowsAsync()))!);
        Assert.DoesNotContain("left", changedBinding.bindings);
        Assert.Contains("right", changedBinding.bindings);
        Assert.Contains("100", changedBinding.bindings);

        // The file's vehicle name still says Roadster after the logger moves.
        // Only an explicit decision can place the second period on the other car.
        var secondCar = Guid.NewGuid();
        await Save("car", secondCar, new { name = "Tourer" });
        var morning = Guid.NewGuid();
        var afternoon = Guid.NewGuid();
        await Save("review.observe", morning, new { recordingId = continuous, key = "AM", startMs = 0, endMs = 300000 });
        await Save("review.observe", afternoon, new { recordingId = continuous, key = "PM", startMs = 300000, endMs = 900000 });
        Assert.Single((await Read()).Stints);
        Assert.DoesNotContain((await View()).Windows, x => x.RecordingId == continuous);

        async Task<ReviewWindow> Confirm(Guid id, Guid car)
        {
            var view = await View();
            var create = Write("review.decide", id, new { digest = view.Digest, decision = "accepted", sessionId, carId = car, explanation = "Noon handover confirmed by crew" });
            Assert.Equal("stored", await Submit(create));
            Assert.Equal("stored", await Submit(create));
            return Assert.Single((await View()).Windows, x => x.PeriodId == id);
        }

        var before = await Confirm(morning, carId);
        var after = await Confirm(afternoon, secondCar);
        var final = await Read();
        Assert.Equal(3, final.Stints.Count);
        Assert.NotEqual(before.StintId, after.StintId);
        Assert.Equal(before.LoggerId, after.LoggerId);
        Assert.Equal(noon, before.End);
        Assert.Equal(noon, after.Start);
        var windows = final.Review!.Windows.Where(x => x.RecordingId == continuous).ToArray();
        Assert.Equal(2, windows.Length);
        Assert.Equal(carId, Assert.Single(windows, x => x.Includes(299999)).CarId);
        Assert.Equal(secondCar, Assert.Single(windows, x => x.Includes(300000)).CarId);
        Assert.Equal(secondCar, Assert.Single(windows, x => x.Includes(899999)).CarId);
        Assert.DoesNotContain(windows, x => x.Includes(900000));

        // The same recording changes car at noon. Reuse the review fixture
        // to check the live authorization before any remote job starts.
        var form = Guid.NewGuid();
        var field = Guid.NewGuid();
        await Save("measurementTemplate", form, new
        {
            templateKey = "Before",
            name = "Before",
            version = 1,
            fields = new[] { new { id = field, key = "pressure", labelEn = "Pressure", position = "corner", type = "number", canonicalUnit = "kPa" } }
        });
        async Task<Guid> Measure(ReviewWindow window)
        {
            var id = Guid.NewGuid();
            await Save("group", id, new
            {
                templateId = form,
                stintId = window.StintId,
                phase = "before_run",
                measuredAt = window.Start,
                measurements = new[] { new { fieldId = field, position = "fl", value = 190 } }
            });
            return id;
        }

        var morningGroup = await Measure(before);
        var afternoonGroup = await Measure(after);
        var reader = await World.AddMemberAsync(cluster, team, "Driver", "driver", cancel);
        await World.AsSignInAsync(cluster, connection => connection.RunAsync(
            "update team.membership set scoped=true where team_id=@team and id=@member",
            cancel, ("team", team.Team), ("member", reader.Membership)), cancel);
        var hash = await World.SignInAsync(cluster, team.Team, reader.User, cancel);
        async Task<TelemetryWindow[]> Visible(byte[] credential)
        {
            var reply = await new TeamDatabase(db).InRequestAsync(credential, r => new RaceStore(r).WindowsAsync(), cancel);
            return Assert.IsType<Entry<TelemetryWindow[]?>.Admitted>(reply).Answer!;
        }
        Assert.Empty(await Visible(hash));
        var other = await World.MakeTeamAsync(cluster, "another", cancel);
        Assert.Empty(await Visible(other.Hash));
        var member = (await Read()).Members.Single(m => m.Id == reader.Membership);
        var grant = Write("scope", reader.Membership, new { scoped = true, scopes = new[] { new { carId = secondCar } } }, member.RowVersion);
        Assert.Equal("stored", await Submit(grant));
        var afternoonOnly = Assert.Single(await Visible(hash));
        Assert.Equal(continuous, afternoonOnly.recording);
        Assert.Equal(300000, afternoonOnly.first);
        Assert.Null(afternoonOnly.fingerprint);
        Assert.NotNull(afternoonOnly.RecordingFingerprint);
        Assert.DoesNotContain(afternoonOnly.RecordingFingerprint, JsonSerializer.Serialize(afternoonOnly), StringComparison.Ordinal);
        Assert.Equal(noon, afternoonOnly.pitOut);
        Assert.Equal(noon, afternoonOnly.zeroUtc.AddMilliseconds(afternoonOnly.first));
        Assert.Equal(after.End, afternoonOnly.pitIn);
        Assert.Contains(afternoonGroup.ToString(), afternoonOnly.context!, StringComparison.Ordinal);
        Assert.DoesNotContain(morningGroup.ToString(), afternoonOnly.context!, StringComparison.Ordinal);
        var revoke = Write("scope", reader.Membership, new { scoped = true, scopes = Array.Empty<object>() },
            (await Read()).Members.Single(m => m.Id == reader.Membership).RowVersion);
        Assert.Equal("stored", await Submit(revoke));
        Assert.Empty(await Visible(hash));

        var extra = Guid.NewGuid();
        var link = Guid.NewGuid();
        await Save("stint", extra, new { sessionId, carId, ord = 4, state = "planned" });
        var left = await File('e', noon.AddHours(10), "L7");
        var right = await File('f', noon.AddHours(10).AddMinutes(8), "L7");
        var start = noon.AddHours(10).AddMinutes(2);
        var end = start.AddMinutes(10);
        async Task<RaceWrite> Link(long revision, params Guid[] recordingIds) =>
            Write("review.link", link, new { digest = (await View()).Digest, stintId = extra, carId, start, end, recordingIds, explanation = "Driver confirmed" }, revision);
        var stale = await Link(0, left);
        await Save("review.clock", left, new { offsetMs = 1000, explanation = "Clock check" });
        Assert.Equal("conflict", await Submit(stale));
        Assert.Equal("invalid", await Submit(await Link(0, left, third)));
        Assert.DoesNotContain((await View()).Periods, p => p.Id == link);
        var attach = await Link(0, left);
        Assert.Equal("stored", await Submit(attach));
        Assert.Equal("stored", await Submit(attach));
        Assert.Equal("conflict", await Submit(await Link(0, right)));
        var replace = Write("review.link", link, new
        {
            digest = (await View()).Digest,
            stintId = extra,
            carId,
            start = start.AddMinutes(1),
            end,
            recordingIds = new[] { right },
            explanation = "Earlier file"
        }, 1);
        Assert.Equal("conflict", await Submit(replace));
        Assert.Equal("stored", await Submit(await Link(1, right)));
        var linked = await View();
        Assert.Equal(2, linked.Evidence(link).Count());
        Assert.Equal(119000, Assert.Single(linked.Windows, x => x.RecordingId == left).FirstMs);
        Assert.Equal(240000, Assert.Single(linked.Windows, x => x.RecordingId == right).LimitMs);
        Assert.Equal("Driver confirmed", linked.Decision(link)!.Explanation);

        async Task<Guid> Detect(char stamp, DateTime zero, int proof, string serial = "L7")
        {
            var id = await File(stamp, zero, serial);
            await using var hand = cluster.AsSuperuser();
            await hand.RunAsync(
                """
                update team.raw_file set import_state='loaded', import_at=now() where team_id=@team and id=@id;
                update team.recording_source set pit_starts=array[0], pit_limits=array[120000], pit_proof=array[@proof]
                where team_id=@team and recording_id=@id;
                """, cancel, ("team", team.Team), ("id", id), ("proof", proof));
            return id;
        }
        async Task<RaceWrite> Next()
        {
            var data = await View();
            return Write("review.detect", data.NextDetection!.Value, new { digest = data.Digest }, 0);
        }
        var slot = noon.AddHours(12);
        var target = Guid.NewGuid();
        await Save("stint", target, new { sessionId, carId, ord = 5, state = "planned", plannedStart = slot, plannedEnd = slot.AddMinutes(10) });
        var opening = await Detect('0', slot, 13);
        var stalePart = await Next();
        var scopedWrite = stalePart with { PersonId = reader.User, MembershipId = reader.Membership };
        var restricted = await new TeamDatabase(db).InRequestAsync(hash, r => new RaceStore(r).WriteAsync(scopedWrite), cancel);
        Assert.Equal("denied", Assert.IsType<Entry<string>.Admitted>(restricted).Answer);
        Assert.Equal("stored", await Submit(stalePart));
        var posted = await View();
        Assert.Null(posted.Decision(stalePart.Id));
        Assert.Null(posted.NextDetection);
        var staleDigest = Write("review.detect", stalePart.Id, new { digest = posted.Digest }, 0);
        var closing = await Detect('1', slot.AddMinutes(2), 14);
        Assert.Equal("conflict", await Submit(staleDigest));
        var complete = await Next();
        Assert.Equal(stalePart.Id, complete.Id);
        Assert.Equal("stored", await Submit(complete));
        Assert.Equal("stored", await Submit(complete));
        var detected = await View();
        Assert.Null(detected.NextDetection);
        Assert.Equal(target, detected.Decision(complete.Id)!.StintId);
        Assert.Equal(new[] { opening, closing }, detected.Evidence(complete.Id).OrderBy(f => f.RecordingId == opening ? 0 : 1).Select(f => f.RecordingId));
        var actual = (await Read()).Stints.Single(t => t.Id == target);
        Assert.Equal(slot, actual.PitOutAt);
        Assert.Equal(slot.AddMinutes(4), actual.PitInAt);

        await Detect('2', slot.AddMinutes(5), 9);
        var partial = await Next();
        Assert.Equal("stored", await Submit(partial));
        var pending = await View();
        Assert.Null(pending.Decision(partial.Id));
        await Save("review.decide", partial.Id, new { digest = pending.Digest, decision = "held", explanation = "Missing pit return" });
        await Detect('3', slot.AddMinutes(7), 15, "unknown");
        var unknown = await Next();
        Assert.Equal("stored", await Submit(unknown));
        var reviewed = await View();
        Assert.Equal("held", reviewed.Decision(partial.Id)!.Decision);
        Assert.Null(reviewed.Decision(unknown.Id));
        Assert.Null(reviewed.NextDetection);

        var tied = Guid.NewGuid();
        var nextSlot = slot.AddHours(1);
        await Save("stint", tied, new { sessionId, carId, ord = 6, state = "planned", plannedStart = nextSlot, plannedEnd = nextSlot.AddMinutes(10) });
        await Detect('4', nextSlot, 15);
        await Detect('5', nextSlot.AddMinutes(5), 15);
        var rival = await Next();
        Assert.Equal("stored", await Submit(rival));
        Assert.Null((await View()).Decision(rival.Id));
        await Save("review.decide", rival.Id, new { digest = (await View()).Digest, decision = "held", explanation = "Crew checking logger" });
        var otherPart = await Next();
        Assert.Equal("stored", await Submit(otherPart));
        Assert.Null((await View()).Decision(otherPart.Id));
        Assert.Null((await View()).NextDetection);

        var unverified = Guid.NewGuid();
        var laterSlot = slot.AddHours(2);
        await Save("stint", unverified, new { sessionId, carId, ord = 7, state = "planned", plannedStart = laterSlot, plannedEnd = laterSlot.AddMinutes(10) });
        var noClaim = await Detect('6', laterSlot, 15);
        var outdated = await Next();
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("update team.recording_source set vehicle=null where team_id=@team and recording_id=@id",
                cancel, ("team", team.Team), ("id", noClaim));
        }
        Assert.Equal("conflict", await Submit(outdated));
        var missing = await Next();
        Assert.Equal("stored", await Submit(missing));
        Assert.Null((await View()).Decision(missing.Id));
        Assert.Null((await View()).NextDetection);
    }
}
