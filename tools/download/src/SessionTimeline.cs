using System.Text.Json;
using Playkitu.Client;
using Playkitu.Issuer;

namespace Playkitu.Retrieval;

public sealed record PlaybackSpan(int Part, double Start, double End, double Offset);

public sealed class SessionTimeline
{
    public const string FileName = "timeline.json";
    public const int MaxBytes = 32 * 1024 * 1024;
    public List<RecordingEvent> Events { get; } = [];
    public List<PlaybackSpan> Spans { get; } = [];

    // Preview navigation is an estimate. Reuse the recorder's qualified Game View
    // acquisition and the same-clock source, encoder and SDK observations. Keep
    // all absolute producer times out of JavaScript's floating point numbers.
    public static decimal? ProducerOrigin(TimingEvidence timing, Guid runId, ulong epoch)
    {
        if (timing.NavigationRangeOverflow || timing.NavigationBridges.Count != 1 ||
            timing.NavigationBridges[0].Run != runId || timing.NavigationBridges[0].Epoch != epoch ||
            timing.Uncertainties.Any(u => u is "reset" or "catalog_clock_ambiguity")) return null;
        decimal? origin = null;
        foreach (var run in timing.NavigationRuns) {
            if (TimingEvidence.Text(run, "producerRunId") != runId.ToString("D") || TimingEvidence.Unsigned(run, "epoch") != epoch
                || !run.TryGetProperty("applicationAcquisitionStart", out var acquisition)
                || TimingEvidence.Text(acquisition, "status") != "estimated"
                || TimingEvidence.Text(acquisition, "producerRunId") != runId.ToString("D")
                || TimingEvidence.Unsigned(acquisition, "epoch") != epoch) return null;
            var ranges = run.GetProperty("ranges");
            if (!ranges.TryGetProperty($"submitted:video:{epoch}", out var submitted)) continue;
            if (TimingEvidence.Unsigned(acquisition, "sessionElapsedEstimateNs", true) is not ulong elapsed ||
                TimingEvidence.Unsigned(acquisition, "inputPtsNs", true) is not ulong pts ||
                !ranges.TryGetProperty($"source:video:{epoch}", out var source) ||
                !ranges.TryGetProperty($"encoded:video:{epoch}", out var encoded) ||
                TimingEvidence.Unsigned(source.GetProperty("first"), "sourcePtsNs", true) != pts ||
                TimingEvidence.Unsigned(encoded.GetProperty("first"), "runningNs", true) != pts) return null;
            foreach (var side in new[] { "first", "last" }) {
                var row = submitted.GetProperty(side);
                if (TimingEvidence.Unsigned(row, "result") != 0 ||
                    TimingEvidence.Unsigned(row, "sdkPts100ns", true) is not ulong sdk ||
                    TimingEvidence.Unsigned(row, "runningNs", true) is not ulong running) return null;
                var candidate = sdk * 100m - running + pts - elapsed;
                // SDK timestamps are floored to 100 ns.
                if (origin.HasValue && Math.Abs(candidate - origin.Value) >= 100) return null;
                origin ??= candidate;
            }
        }
        return origin;
    }

    public async Task IndexSection(string directory, RetrievalBundle bundle, int firstPart, CancellationToken ct)
    {
        if (Events.Count == 0 || bundle.Media.Count == 0) return;
        var timing = await RetrievalService.ReadTimingAsync(directory, bundle, ct);
        foreach (var media in bundle.Media) {
            var part = firstPart++;
            if (!media.ProbeComplete || media.Probe is null ||
                ProducerOrigin(timing, media.RunId, media.Epoch) is not decimal origin) continue;
            // The downloader has already bound each probe to its MKV and validated its size.
            using var probe = TimingEvidence.Parse(await File.ReadAllBytesAsync(RetrievalService.LocalFile(directory, media.Probe.File), ct));
            var tracks = probe.RootElement.GetProperty("tracks").EnumerateArray().Where(t => TimingEvidence.Text(t, "kind") == "video").ToArray();
            if (tracks.Length == 1) AddSpans(part, origin, tracks[0].GetProperty("decoded").GetProperty("spans"));
        }
    }

    public void AddSpans(int part, decimal origin, JsonElement spans)
    {
        foreach (var span in spans.EnumerateArray()) {
            if (Spans.Count >= 200000) throw new RetrievalError("timeline_span_limit");
            if (ProbeEvidence.Decimal(span, "firstPtsNs") is not ulong first ||
                ProbeEvidence.Decimal(span, "observedEndPtsNs") is not ulong end || end <= first ||
                ProbeEvidence.Decimal(span, "firstStreamNs") is not ulong stream ||
                ProbeEvidence.Decimal(span, "observedEndStreamNs") is not ulong stop || stop <= stream ||
                end - first != stop - stream || first < origin || end - origin > 86400000000000m) continue;
            Spans.Add(new(part, (double)(first - origin) / 1e9, (double)(end - origin) / 1e9, stream / 1e9));
        }
    }

    public async Task Save(string directory, PlaytestDownload result)
    {
        if (Events.Count == 0) return;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new {
            events = Events.OrderBy(e => e.Milliseconds), spans = Spans.OrderBy(s => s.Start)
        }, Wire.Json);
        if (bytes.Length > MaxBytes) throw new RetrievalError("timeline_size_limit");
        await File.WriteAllBytesAsync(Path.Combine(directory, FileName), bytes);
        result.EventCount = Events.Count;
    }
}
