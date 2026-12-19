using NUnit.Framework;
using Playkitu.Retrieval;
using System.Net;
using System.Text.Json;
using Playkitu.Client;

namespace Retrieval.Tests;

[TestFixture]
public sealed class PlaytestLibraryTests
{
    private sealed class Converter(bool succeed = true) : IPlaybackConverter
    {
        public int Calls;
        public async Task<bool> ConvertAsync(string input, string output, CancellationToken ct) {
            Calls++; if (succeed) await File.WriteAllBytesAsync(output, [0, 1, 2, 3], ct); return succeed;
        }
    }
    private string root = "";
    [SetUp] public void Setup() { root = Path.Combine(Path.GetTempPath(), "playkitu-library-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root); }
    [TearDown] public void Cleanup() { Directory.Delete(root, true); }

    [TestCase("normal", 2)]
    [TestCase("origin", 0)]
    [TestCase("encoded", 0)]
    [TestCase("reset", 0)]
    public async Task TimelineRequiresConsistentAcquisitionAndProducerClocks(string fault, int count)
    {
        var (store, index, probe) = SelectedMappingTests.NavigationSource(fault);
        var run = index["producerRuns"]![0]!;
        run["epoch"] = 0;
        run["applicationAcquisitionStart"] = new System.Text.Json.Nodes.JsonObject {
            ["status"] = "estimated", ["producerRunId"] = FixtureStore.Run.ToString("D"), ["epoch"] = 0,
            ["inputPtsNs"] = 0, ["sessionElapsedEstimateNs"] = 1500000000
        };
        store.Ready(index);
        store.Add("log", 0, System.Text.Encoding.UTF8.GetBytes(RecordingEvent.Format(1510, "Action", "Test", "Arena", 1, 2, 3) + "\n"));
        var output = Path.Combine(root, "preview");
        var result = await new PlaytestLibrary(store, probe, new Converter()).DownloadAsync(FixtureStore.Id, output, _ => { }, default);
        Assert.That(result.EventCount, Is.EqualTo(1));
        Assert.That(result.Parts.Count, Is.EqualTo(1));
        using var data = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, SessionTimeline.FileName)));
        var spans = data.RootElement.GetProperty("spans");
        Assert.That(spans.GetArrayLength(), Is.EqualTo(count));
        if (count != 0) Assert.That(spans[0].GetProperty("start").GetDouble(), Is.EqualTo(1.5));
    }

    [Test] public void TimelinePreservesDecodedHolesAndLargeProducerTimes()
    {
        var timeline = new SessionTimeline();
        using var spans = JsonDocument.Parse("""
            [{"firstPtsNs":"1800000000000000000","observedEndPtsNs":"1800000001000000000","firstStreamNs":"0","observedEndStreamNs":"1000000000"},
             {"firstPtsNs":"1800000002000000000","observedEndPtsNs":"1800000003000000000","firstStreamNs":"2000000000","observedEndStreamNs":"3000000000"},
             {"firstPtsNs":"1800000003000000000"}]
            """);
        timeline.AddSpans(3, 1799999990000000000m, spans.RootElement);
        Assert.That(timeline.Spans, Is.EqualTo(new[] { new PlaybackSpan(3, 10, 11, 0), new PlaybackSpan(3, 12, 13, 2) }));
    }

    [Test] public async Task LogOnlyTimelineIgnoresMalformedLinesAndSortsBySessionClock()
    {
        var store = new FixtureStore();
        string line = RecordingEvent.Format(8000, "Activity", "Won", "Arena", 0, 0, -3.5f, "", "-match", true);
        store.Add("log", 0, System.Text.Encoding.UTF8.GetBytes($"other diagnostics\n{line}\n{line}|extra\n{RecordingEvent.Prefix}bad\n"));
        store.Add("log", 1, System.Text.Encoding.UTF8.GetBytes(RecordingEvent.Format(300, "Activity", "Start", "Arena", 0, 0, 0, "", "+match") + "\n"));
        var result = await new PlaytestLibrary(store, new FixtureProbe(), new Converter())
            .DownloadAsync(FixtureStore.Id, Path.Combine(root, "events"), _ => { }, default, false);
        Assert.That(result.EventCount, Is.EqualTo(2));
        using var data = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root, "events", SessionTimeline.FileName)));
        var events = data.RootElement.GetProperty("events");
        Assert.That(events[0].GetProperty("milliseconds").GetInt32(), Is.EqualTo(300));
        Assert.That(events[1].GetProperty("z").GetDouble(), Is.EqualTo(-3.5));
        Assert.That(data.RootElement.GetProperty("spans").GetArrayLength(), Is.Zero);
    }

    [Test] public async Task MetadataDownloadReportsFileProgressWithinASinglePage()
    {
        var store = new FixtureStore();
        for (int n = 0; n < 8; n++) store.Add("log", n, System.Text.Encoding.UTF8.GetBytes($"Log {n}\n"));
        var updates = new List<string>();
        var result = await new PlaytestLibrary(store, new FixtureProbe(), new Converter())
            .DownloadAsync(FixtureStore.Id, Path.Combine(root, "progress"), updates.Add, default, includeVideo: false);
        Assert.That(result.Status, Is.EqualTo("logs_downloaded"));
        Assert.That(updates.Any(s => s.Contains("Checked 1 of 8 files")), Is.True,
            "A multi-minute metadata page must report completed files before the page finishes.");
        Assert.That(updates.Any(s => s.Contains("Checked 8 of 8 files")), Is.True);
    }

    [Test] public async Task MediaTransferReportsActualBytesBeforeCompletion()
    {
        var bytes = new byte[65536]; var updates = new List<long>();
        using var output = new MemoryStream();
        var budget = new TransferBudget(new RetrievalLimits());
        await budget.CopyAsync(new MemoryStream(bytes), output, bytes.Length, false, default, copied => {
            Assert.That(output.Length, Is.EqualTo(copied));
            updates.Add(copied);
        });
        Assert.That(updates, Is.Not.Empty);
        Assert.That(updates.Any(n => n > 0 && n < bytes.Length), Is.True);
        Assert.That(updates.Last(), Is.EqualTo(bytes.Length));
    }

    [TestCase(true), TestCase(false)]
    public async Task MissingVideoAndLogsOnlyDownloadsExposeOnlyRecognizedRecorderFailureCodes(bool includeVideo)
    {
        var f = new FixtureStore(); // No media/ACK claims, just the uploaded failure log.
        f.Add("log", 0, System.Text.Encoding.UTF8.GetBytes("ordinary log line\n" +
            RecordingDiagnostics.FailureLogPrefix + "native_initialization_failed\n" +
            RecordingDiagnostics.StartupLogPrefix + "native_initialization_failed|2|57|0|0|0||\n" +
            RecordingDiagnostics.StartupLogPrefix + "native_initialization_failed|3|57|0|0|0||Bearer fake-private-test-value\n" +
            RecordingDiagnostics.StartupLogPrefix + "audio_format_unsupported|3|57|0|0|0||\n" +
            RecordingDiagnostics.FailureLogPrefix + "Bearer fake-private-test-value\n"));
        var output = Path.Combine(root, "failure");
        var result = await new PlaytestLibrary(f, new FixtureProbe(), new Converter())
            .DownloadAsync(FixtureStore.Id, output, _ => { }, default, includeVideo);
        Assert.That(result.FailureCode, Is.EqualTo("native_initialization_failed"));
        Assert.That(result.StartupDiagnostics, Does.StartWith("GStreamer initialized at 57 ms").And.Contain("SDK accepted video unknown, audio unknown"));
        Assert.That(result.Parts, Is.Empty); Assert.That(f.MediaReads, Is.Zero);
        Assert.That(result.Status, Is.EqualTo(includeVideo ? "no_video" : "logs_downloaded"));
        var saved = JsonSerializer.Deserialize<PlaytestDownload>(await File.ReadAllTextAsync(Path.Combine(output, "playtest.json")), Playkitu.Issuer.Wire.Json)!;
        Assert.That(saved.FailureCode, Is.EqualTo(result.FailureCode));
        Assert.That(saved.StartupDiagnostics, Is.EqualTo(result.StartupDiagnostics));
    }

    [TestCase("[playkitu-recording-failure-v1] native_startup_timeout", "native_startup_timeout")]
    [TestCase("[playkitu-recording-failure-v1] audio_format_unsupported", "audio_format_unsupported")]
    [TestCase("[playkitu-recording-failure-v1] secret_test_value", null)]
    [TestCase("[playkitu-recording-failure-v1] audio_format_unsupported extra text", null)]
    [TestCase("ordinary log audio_format_unsupported", null)]
    public void RecorderFailureMarkersRejectUnknownOrUnframedText(string line, string? expected)
        => Assert.That(RecordingDiagnostics.ReadFailureLogLine(line), Is.EqualTo(expected));

    [Test] public async Task FutureRecordingsShowDeclaredUsernameWithoutALocalLabel()
    {
        var f = new FixtureStore();
        f.State.Build = new("test", PlayerDisplayName: "Fozo");
        var listing = await new PlaytestLibrary(f, new FixtureProbe(), new Converter())
            .ListAsync(new(2026, 10, 15), new(2026, 10, 15), default);
        Assert.That(listing.Sessions.Single().PlayerName, Is.EqualTo("Fozo"));
    }

    [Test] public async Task ListingShowsObservedSessionLengthWithoutUsingTheFourHourDeadline()
    {
        var f = new FixtureStore();
        f.State.OnDemand = true;
        f.State.LastSeen = f.State.AdmittedAt!.Value.AddSeconds(137);
        f.State.EndsAt = f.State.AdmittedAt.Value.AddHours(4);
        var listing = await new PlaytestLibrary(f, new FixtureProbe(), new Converter())
            .ListAsync(new(2026, 10, 15), new(2026, 10, 15), default);
        Assert.That(listing.Sessions.Single().DurationSeconds, Is.EqualTo(137));
        f.State.LastSeen = default; // Legacy rows have no trustworthy session end.
        listing = await new PlaytestLibrary(f, new FixtureProbe(), new Converter())
            .ListAsync(new(2026, 10, 15), new(2026, 10, 15), default);
        Assert.That(listing.Sessions.Single().DurationSeconds, Is.Null);
    }

    [Test] public async Task LogsOnlyDownloadIncludesUnreferencedLogsWithoutReadingMedia()
    {
        var f = new FixtureStore(); f.Ready();
        f.Add("log", 3, System.Text.Encoding.UTF8.GetBytes("A real uploaded log line\n"));
        var converter = new Converter();
        var output = Path.Combine(root, "logs");
        var result = await new PlaytestLibrary(f, new FixtureProbe(), converter)
            .DownloadAsync(FixtureStore.Id, output, _ => { }, default, includeVideo: false);
        Assert.That(result.Status, Is.EqualTo("logs_downloaded"));
        Assert.That(f.MediaReads, Is.Zero);
        Assert.That(converter.Calls, Is.Zero);
        Assert.That(result.Logs.Single().Sequence, Is.EqualTo(3));
        var file = PlaytestLibrary.LogFile(output, result.Logs.Single().File);
        Assert.That(await File.ReadAllTextAsync(file), Is.EqualTo("A real uploaded log line\n"));
        Assert.That(() => PlaytestLibrary.LogFile(output, "../private.txt"), Throws.TypeOf<RetrievalError>());
    }

    [Test] public async Task ListingUsesAdmissionDayIgnoresStaleIndexAndDeduplicates()
    {
        var f = new FixtureStore(); var lib = new PlaytestLibrary(f, new FixtureProbe(), new Converter());
        var listing = await lib.ListAsync(new(2026, 10, 14), new(2026, 10, 16), default);
        Assert.That(listing.Sessions, Has.Count.EqualTo(1));
        Assert.That(listing.Sessions[0].SessionId, Is.EqualTo(FixtureStore.Id));
        Assert.That(listing.MayBeTruncated, Is.False);
        Assert.That(async () => await lib.ListAsync(new(2026, 1, 1), new(2026, 2, 2), default), Throws.TypeOf<RetrievalError>());
    }
    [Test] public void WindowsRetainLastFragmentStartAndSplitAtTenMinutesWithoutOverlap()
    {
        var windows = PlaytestLibrary.Windows(new ulong[] { 5000, 5000, 604999, 605000, 99999999 }.Select(t => new ClaimDigest("hash", "owner", t)));
        Assert.That(windows, Has.Length.EqualTo(3));
        Assert.That(windows[0].Contains(604999), Is.True); Assert.That(windows[0].Contains(605000), Is.False);
        Assert.That(windows[1].Contains(605000), Is.True);
        Assert.That(windows.All(w => w.To100ns - w.From100ns <= 600UL * 10000000), Is.True);
    }
    [Test] public async Task PaginationReturnsAllOneHundredFortyTwoSessionsAcrossDatesWithoutTruncation()
    {
        var store = new FixtureStore();
        for (var n = 0; n < 142; n++) store.SessionRows.Add(new() { SessionId = Guid.NewGuid(), AdmissionId = Guid.NewGuid().ToString("N"), Generation = 1,
            AdmittedAt = DateTimeOffset.Parse(n < 135 ? "2026-10-16T00:00:00Z" : "2026-10-15T00:00:00Z").AddMinutes(n), Status = "active", OnDemand = true,
            StreamArn = "owned-stream", Slot = -1 });
        var library = new PlaytestLibrary(store, new FixtureProbe(), new Converter());
        var all = new List<PlaytestSummary>(); string? cursor = null;
        do {
            var page = await library.ListAsync(new(2026, 10, 15), new(2026, 10, 16), default, cursor);
            Assert.That(page.Sessions.Count, Is.LessThanOrEqualTo(50));
            Assert.That(page.MayBeTruncated, Is.False); all.AddRange(page.Sessions); cursor = page.NextCursor;
        } while (cursor is not null);
        Assert.That(all.Select(s => s.SessionId).Distinct().Count(), Is.EqualTo(142));
        Assert.That(all.Select(s => s.StartedUtc), Is.Ordered.Descending);
        Assert.That(all.All(s => s.HasVideoSlot), Is.True);
        Assert.That(store.SessionPageLimits.All(n => n is >= 1 and <= 50), Is.True);
    }
    [Test] public async Task PageCursorCannotBeReusedForAnotherDateRange()
    {
        var store = new FixtureStore();
        for (var n = 0; n < 51; n++) store.SessionRows.Add(new() { SessionId = Guid.NewGuid(), AdmissionId = Guid.NewGuid().ToString("N"), Generation = 1,
            AdmittedAt = DateTimeOffset.Parse("2026-10-16T00:00:00Z").AddMinutes(n) });
        var library = new PlaytestLibrary(store, new FixtureProbe(), new Converter());
        var page = await library.ListAsync(new(2026, 10, 15), new(2026, 10, 16), default);
        await Assert.ThrowsAsync<RetrievalError>(() => library.ListAsync(new(2026, 10, 14), new(2026, 10, 16), default, page.NextCursor));
    }
    [Test] public async Task DedicatedSessionDownloadsMediaWithoutAnyPoolSlot()
    {
        var store = new FixtureStore(); store.State.OnDemand = true; store.State.Slot = -1;
        store.State.StreamArn = "arn:aws:kinesisvideo:us-east-2:123456789012:stream/playkitu-slot-session-" + store.State.AdmissionId + "/1234";
        store.Ready();
        var result = await new PlaytestLibrary(store, new FixtureProbe(), new Converter()).DownloadAsync(FixtureStore.Id, Path.Combine(root, "dedicated"), _ => { }, default);
        Assert.That(result.Status, Is.EqualTo("downloaded")); Assert.That(result.Parts, Has.Count.EqualTo(1)); Assert.That(store.MediaReads, Is.EqualTo(1));
    }
    [TestCase(true)] [TestCase(false)]
    public async Task DownloadReusesActualReceiptAndClaimAttributionAndRetainsOriginalWhenPreviewFails(bool converted)
    {
        var f = new FixtureStore(); f.Ready(); var converter = new Converter(converted);
        var result = await new PlaytestLibrary(f, new FixtureProbe(), converter).DownloadAsync(FixtureStore.Id, Path.Combine(root, "download"), _ => { }, default);
        Assert.That(result.Status, Is.EqualTo("downloaded")); Assert.That(result.Parts, Has.Count.EqualTo(1));
        Assert.That(f.RequestedFragments.SelectMany(x => x), Is.EqualTo(new[] { "frag1" }));
        Assert.That(File.ReadAllBytes(PlaytestLibrary.PlaybackFile(Path.Combine(root, "download"), result.Parts[0].Original)), Is.EqualTo(f.Media));
        Assert.That(result.Parts[0].Preview is not null, Is.EqualTo(converted));
        Assert.That(File.Exists(Path.Combine(root, "download", "metadata-00", "page.json")), Is.True);
    }
    [Test] public async Task MissingClaimDoesNotGuessMediaFromTheSharedStream()
    {
        var f = new FixtureStore(); var timing = f.Index(); timing["records"] = new System.Text.Json.Nodes.JsonArray(); f.Ready(timing);
        var result = await new PlaytestLibrary(f, new FixtureProbe(), new Converter()).DownloadAsync(FixtureStore.Id, Path.Combine(root, "download"), _ => { }, default);
        Assert.That(f.MediaReads, Is.Zero); Assert.That(result.Parts, Is.Empty);
        Assert.That(result.Issues, Does.Contain("no_persisted_video_fragments"));
    }
    [TestCase("../secret.txt")] [TestCase("section-00/../../secret.txt")] [TestCase("metadata-00/bundle.json")]
    public void MediaRoutesRejectArbitraryLocalPaths(string path) => Assert.That(() => PlaytestLibrary.PlaybackFile(root, path), Throws.TypeOf<RetrievalError>());

    [Test] public async Task CancellationOfBlockedMediaRetainsMetadataAndReportsCancelled()
    {
        var f = new FixtureStore { BlockMedia = true }; f.Ready();
        using var cancel = new CancellationTokenSource();
        // Cancel when the blocked media read actually starts. A wall-clock timer
        // could cancel during metadata I/O on a busy machine and test a different path.
        f.OnMediaRead = cancel.Cancel;
        var directory = Path.Combine(root, "cancelled");
        var result = await new PlaytestLibrary(f, new FixtureProbe(), new Converter()).DownloadAsync(FixtureStore.Id, directory, _ => { }, cancel.Token);
        Assert.That(result.Status, Is.EqualTo("cancelled"));
        Assert.That(File.Exists(Path.Combine(directory, "playtest.json")), Is.True);
        Assert.That(File.Exists(Path.Combine(directory, "metadata-00", "page.json")), Is.True);
        Assert.That(f.MediaReads, Is.EqualTo(1));
    }

    [Test] public async Task LocalHttpBrowserListsDownloadsSupportsRangeAndBlocksCrossSiteRequests()
    {
        var f = new FixtureStore(); f.Ready();
        string uploadedLog = "Uploaded log contents\n" + RecordingDiagnostics.FailureLogPrefix + "native_startup_timeout\n"
            + RecordingDiagnostics.StartupLogPrefix + "native_startup_timeout|4|270|0|0|0||\n";
        uploadedLog += RecordingEvent.Format(2500, "Activity", "Finished", "Arena", 1, 2, 3) + "\n";
        f.Add("log", 3, System.Text.Encoding.UTF8.GetBytes(uploadedLog));
        var lib = new PlaytestLibrary(f, new FixtureProbe(), new Converter());
        using var stop = new CancellationTokenSource(); var ready = new TaskCompletionSource<string>();
        var server = LibraryBrowser.RunAsync(lib, root, false, stop.Token, url => ready.SetResult(url));
        try {
            var url = await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
            // The suite deliberately blocks outbound proxies. This client talks
            // only to our ephemeral loopback listener, never the cloud fixture.
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(url) };
            Assert.That(await http.GetStringAsync(""), Does.Contain("Playtest library"));
            using var list = JsonDocument.Parse(await http.GetStringAsync("sessions?from=2026-10-15&to=2026-10-15"));
            Assert.That(list.RootElement.GetProperty("sessions").GetArrayLength(), Is.EqualTo(1));
            var blocked = await http.PostAsync("download/" + FixtureStore.Id, null); Assert.That(blocked.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            using var hostile = new HttpRequestMessage(HttpMethod.Get, "jobs"); hostile.Headers.Add("Origin", "https://example.invalid");
            Assert.That((await http.SendAsync(hostile)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            http.DefaultRequestHeaders.Add("X-Playkitu", "1");
            using var name = new StringContent(JsonSerializer.Serialize("Test player <&>"), System.Text.Encoding.UTF8, "application/json");
            Assert.That((await http.PostAsync("player-name/" + FixtureStore.Id, name)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using var namedListing = JsonDocument.Parse(await http.GetStringAsync("sessions?from=2026-10-15&to=2026-10-15"));
            Assert.That(namedListing.RootElement.GetProperty("sessions")[0].GetProperty("playerName").GetString(), Is.EqualTo("Test player <&>"));
            Assert.That(File.ReadAllText(Path.Combine(root, "player-names.json")), Does.Contain("Test player"));
            f.State.Build = f.State.Build with { PlayerDisplayName = "Actual game username" };
            using var recordedListing = JsonDocument.Parse(await http.GetStringAsync("sessions?from=2026-10-15&to=2026-10-15"));
            var recorded = recordedListing.RootElement.GetProperty("sessions")[0];
            Assert.That(recorded.GetProperty("playerName").GetString(), Is.EqualTo("Actual game username"));
            Assert.That(recorded.GetProperty("hasRecordedPlayerName").GetBoolean(), Is.True);
            using var download = JsonDocument.Parse(await (await http.PostAsync("download/" + FixtureStore.Id, null)).Content.ReadAsStringAsync());
            var id = download.RootElement.GetProperty("jobId").GetGuid();
            var done = false;
            for (var n = 0; n < 100 && !done; n++) { using var state = JsonDocument.Parse(await http.GetStringAsync("jobs")); done = state.RootElement[0].GetProperty("finished").GetBoolean(); if (!done) await Task.Delay(25); }
            Assert.That(done, Is.True);
            using var finishedJobs = JsonDocument.Parse(await http.GetStringAsync("jobs"));
            var job = finishedJobs.RootElement[0];
            Assert.That(job.GetProperty("result").GetProperty("eventCount").GetInt32(), Is.EqualTo(1));
            Assert.That(job.GetProperty("result").TryGetProperty("events", out _), Is.False);
            using var timeline = JsonDocument.Parse(await http.GetStringAsync($"timeline/{id}"));
            Assert.That(timeline.RootElement.GetProperty("events")[0].GetProperty("title").GetString(), Is.EqualTo("Finished"));
            Assert.That(job.GetProperty("progressAt").GetDateTimeOffset(), Is.GreaterThanOrEqualTo(job.GetProperty("createdAt").GetDateTimeOffset()));
            Assert.That(finishedJobs.RootElement[0].GetProperty("result").GetProperty("failureCode").GetString(), Is.EqualTo("native_startup_timeout"));
            Assert.That(job.GetProperty("result").GetProperty("startupDiagnostics").GetString(), Does.Contain("entering PLAYING at 270 ms"));
            using var media = new HttpRequestMessage(HttpMethod.Get, $"media/{id}/0/preview"); media.Headers.Range = new(1, 2);
            using var response = await http.SendAsync(media);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.PartialContent));
            Assert.That(await response.Content.ReadAsByteArrayAsync(), Is.EqualTo(new byte[] { 1, 2 }));
            Assert.That((await http.GetAsync("media/" + id + "/0/unknown")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            using var archive = new System.IO.Compression.ZipArchive(new MemoryStream(await http.GetByteArrayAsync("logs/" + id)));
            using var log = new StreamReader(archive.GetEntry("logs-000003.log")!.Open());
            Assert.That(await log.ReadToEndAsync(), Is.EqualTo(uploadedLog));
            using var notes = new StreamReader(archive.GetEntry("download-notes.txt")!.Open());
            Assert.That(await notes.ReadToEndAsync(), Does.Contain("Recorder failure code: native_startup_timeout").And.Contain("entering PLAYING at 270 ms"));
        } finally { stop.Cancel(); try { await server; } catch (OperationCanceledException) { } }
    }
}
