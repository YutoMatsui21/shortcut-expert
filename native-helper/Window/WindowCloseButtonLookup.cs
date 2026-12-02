using System.Text.Json;
using static NativeMethods;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal sealed record WindowCloseButtonSample(
    CloseWindow Target,
    Point Point,
    Rect Bounds,
    uint Dpi,
    long Layout
);

// The observer owns this cache on its message-loop thread. Only the worker queries UIA.
internal sealed class WindowCloseButtonLookup(
    Func<WindowCloseButtonSample, Task<bool>>? inspect = null
) : IDisposable
{
    private const int RefreshMs = 150;
    private const int LifetimeMs = 450;

    private sealed record Observation(WindowCloseButtonSample Sample, long At, long Revision);

    private sealed record Query(Observation Observation, Task<bool> Result);

    private Query? pending;
    private Observation? verified,
        pressed;
    private UiaWorker? worker;
    private long next,
        revision;

    internal bool IsDue(long at) => pending?.Result.IsCompleted ?? at >= next;

    internal void Observe(WindowCloseButtonSample? sample, long at)
    {
        CompleteReady(sample, at);
        if (pending is not null)
            return;
        if (verified?.Sample != sample)
            verified = null;
        if (at < next)
            return;
        next = at + RefreshMs;
        if (sample is not null)
            pending = new(new(sample, at, revision), StartQuery(sample));
    }

    private void CompleteReady(WindowCloseButtonSample? sample, long at)
    {
        if (pending is not { Result.IsCompleted: true } request)
            return;
        pending = null;
        var observation = request.Observation;
        if (observation.Revision != revision || observation.Sample != sample)
            return;
        verified =
            request.Result.IsCompletedSuccessfully
            && request.Result.Result
            && Fresh(observation, at)
                ? observation
                : null;
    }

    private Task<bool> StartQuery(WindowCloseButtonSample sample)
    {
        if (inspect is not null)
            return inspect(sample);
        var child = worker ??= new("--close-button-worker", 16);
        var request = new WindowCloseButtonInspection.Request(
            sample.Target.Handle.ToInt64(),
            sample.Target.Process,
            sample.Target.Thread,
            sample.Point.X,
            sample.Point.Y
        );
        return Task.Run(() => child.Read<bool>(JsonSerializer.Serialize(request)));
    }

    internal bool Confirmed(WindowCloseButtonSample sample, long at)
    {
        CompleteReady(sample, at);
        return verified is { } hit && hit.Sample == sample && Fresh(hit, at);
    }

    internal void RememberPress() => pressed = verified;

    internal bool ConfirmedPress(WindowCloseButtonSample sample, long at) =>
        pressed is { } hit && hit.Sample == sample && Fresh(hit, at);

    internal nint PressedWindow => pressed?.Sample.Target.Handle ?? 0;

    internal bool PressGeometryMatches(Rect bounds, uint dpi, long layout) =>
        pressed is { Sample: var sample }
        && sample.Bounds.Equals(bounds)
        && sample.Dpi == dpi
        && sample.Layout == layout;

    private static bool Fresh(Observation observation, long at) =>
        at - observation.At is >= 0 and <= LifetimeMs;

    internal void PointerMoved(Point point)
    {
        if (
            (pressed ?? verified ?? CurrentObservation) is { } hit
            && !hit.Sample.Point.Equals(point)
        )
            Invalidate();
    }

    private Observation? CurrentObservation =>
        pending?.Observation is { } hit && hit.Revision == revision ? hit : null;

    internal void InvalidateWindow(nint window)
    {
        if (HasEvidenceFor(window))
            Invalidate();
    }

    private bool HasEvidenceFor(nint window) =>
        PressedWindow == window
        || verified?.Sample.Target.Handle == window
        || CurrentObservation?.Sample.Target.Handle == window;

    internal void Invalidate()
    {
        revision++;
        verified = pressed = null;
        next = 0;
    }

    internal void Stop()
    {
        Invalidate();
        pending = null;
        worker?.Dispose();
        worker = null;
    }

    public void Dispose() => Stop();
}
