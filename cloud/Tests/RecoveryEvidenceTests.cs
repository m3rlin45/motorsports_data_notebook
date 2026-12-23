using System.Net;
using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.Recovery;
using InfernoCloud.Schema;
using InfernoCloud.SignIn;
using SecurityEvent = InfernoCloud.Recovery.SecurityEvent;

namespace InfernoCloud.Tests;

public sealed class RecoveryEvidenceTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public void EachDeclaredCriticalEventHasValidationAndARecoveryAction()
    {
        Assert.Equal(SecurityPolicy.CriticalEventKinds.Order(StringComparer.Ordinal), Replay.SupportedEventKinds.Order(StringComparer.Ordinal));
        foreach (var kind in SecurityPolicy.CriticalEventKinds)
        {
            var entry = new SecurityEvent(1, Guid.NewGuid(), DateTimeOffset.UtcNow, kind,
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "driver", "admin", "ended");
            var operation = new SecurityOperation(2, Guid.NewGuid(), [entry]);
            Assert.Single(LedgerEvidence.Inventory([operation]));
            var malformed = entry with { AccountId = null, TeamId = null, TargetId = null };
            Assert.Throws<RecoveryRefused>(() => LedgerEvidence.Inventory([operation with { Events = [malformed] }]));
            Assert.Throws<RecoveryRefused>(() => LedgerEvidence.Inventory([operation with { Events = [entry with { Kind = "unknown" }] }]));
        }
    }

    [Fact]
    public void OnlyIdenticalCompleteIntentAndConfirmationCanProveOperationCommitment()
    {
        var account = Guid.NewGuid();
        var id = Guid.NewGuid();
        var first = new SecurityEvent(1, Guid.NewGuid(), DateTimeOffset.UtcNow, "account-deleted", account, null, null, null, null, null);
        var second = new SecurityEvent(1, Guid.NewGuid(), DateTimeOffset.UtcNow, "credential-deleted", account, null, Guid.NewGuid(), null, null, null);
        var operation = new SecurityOperation(2, id, [first, second]);
        Assert.False(LedgerEvidence.Match([(operation, false)])[id].Confirmed);
        Assert.True(LedgerEvidence.Match([(operation, false), (operation, false), (operation with { Events = [second, first] }, true)])[id].Confirmed);
        Assert.Throws<RecoveryRefused>(() => LedgerEvidence.Match([(operation, true)]));
        Assert.Throws<RecoveryRefused>(() => LedgerEvidence.Match([(operation, false), (operation with { Events = [first] }, true)]));
        Assert.Throws<RecoveryRefused>(() => LedgerEvidence.Match([(operation, false), (operation with { Events = [second] }, false)]));
        Assert.Throws<RecoveryRefused>(() => LedgerEvidence.Match([(operation with { Events = [first, first] }, false)]));
        Assert.Throws<RecoveryRefused>(() => LedgerEvidence.Match([(operation, false), (operation with { OperationId = Guid.NewGuid() }, false)]));
    }

    [Fact]
    public async Task IndependentInventoryPaginatesPinsGenerationsAndRefusesPartialOrChangedDownloads()
    {
        var operation = new SecurityLedgerOperation(Guid.NewGuid(),
            [new SecurityLedgerEvent(Guid.NewGuid(), DateTime.UtcNow, "account-deleted", Guid.NewGuid(), null, null, null, null, null, null, null)]);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(operation, SecurityLedgerJson.Default.SecurityLedgerOperation);
        var names = new[] { $"security/{operation.OperationId:D}/intent-{Guid.NewGuid():D}.json", $"security/{operation.OperationId:D}/committed-{Guid.NewGuid():D}.json" };
        var records = names.ToDictionary(name => name, _ => bytes, StringComparer.Ordinal);
        using var client = new HttpClient(new VaultHandler(records));
        var root = Directory.CreateTempSubdirectory("recovery-inventory");
        try
        {
            var now = DateTimeOffset.UtcNow;
            var objects = Path.Combine(root.FullName, "objects");
            var manifest = await VaultInventory.DownloadAsync(client, "independent-vault-example", "backup", now, now, objects, Cancel);
            Assert.Equal(2, manifest.Objects.Length);
            Assert.True(LedgerEvidence.ReadObjects(objects, manifest)[operation.OperationId].Confirmed);
            var file = Path.Combine(objects, names[0]["security/".Length..]);
            File.Delete(file);
            Assert.Throws<RecoveryRefused>(() => LedgerEvidence.ReadObjects(objects, manifest));
            File.WriteAllText(file, "{}");
            Assert.Throws<RecoveryRefused>(() => LedgerEvidence.ReadObjects(objects, manifest));
            // Even an authentic object with a matching generation/hash can have a malformed
            // payload. Its existence cannot supply commitment evidence.
            using var malformed = new HttpClient(new VaultHandler(names.ToDictionary(name => name, _ => "{}"u8.ToArray())));
            var malformedObjects = Path.Combine(root.FullName, "malformed");
            var malformedManifest = await VaultInventory.DownloadAsync(malformed, "independent-vault-example", "backup", now, now,
                malformedObjects, Cancel);
            Assert.Throws<JsonException>(() => LedgerEvidence.ReadObjects(malformedObjects, malformedManifest));
            // A failed or changing listing cannot produce an inventory manifest.
            using var changing = new HttpClient(new VaultHandler(records, changes: true));
            await Assert.ThrowsAsync<RecoveryRefused>(() => VaultInventory.DownloadAsync(changing, "independent-vault-example", "backup", now, now,
                Path.Combine(root.FullName, "changing"), Cancel));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class VaultHandler(IReadOnlyDictionary<string, byte[]> objects, bool changes = false) : HttpMessageHandler
    {
        private int listings;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/o", StringComparison.Ordinal))
            {
                Assert.Contains("prefix=security%2F", uri.Query);
                var secondPage = uri.Query.Contains("pageToken=next", StringComparison.Ordinal);
                var names = objects.Keys.Order(StringComparer.Ordinal).ToArray();
                if (!secondPage)
                    listings++;
                var items = (changes && listings > 1 ? names[..1] : names).Skip(secondPage ? 1 : 0).Take(1)
                    .Select(name => new { name, generation = "12345" });
                var body = JsonSerializer.Serialize(new { items, nextPageToken = secondPage || (changes && listings > 1) ? null : "next" },
                    new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
            }
            Assert.Contains("alt=media&generation=12345", uri.Query);
            var name = Uri.UnescapeDataString(uri.AbsolutePath[(uri.AbsolutePath.IndexOf("/o/", StringComparison.Ordinal) + 3)..]);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(objects[name]) });
        }
    }
}
