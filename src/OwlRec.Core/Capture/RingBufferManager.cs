namespace OwlRec.Core.Capture;

public sealed record SegmentEntry(
    long Index,
    string FilePath,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    bool IsFinalized
);

public sealed class RingBufferManager
{
    private readonly object _gate = new();
    private readonly List<SegmentEntry> _segments = [];
    private readonly Dictionary<Guid, PinEntry> _pins = [];

    private sealed class PinEntry
    {
        public DateTimeOffset StartUtc { get; init; }
        public DateTimeOffset? EndUtc { get; set; }
    }

    public sealed class PinHandle : IDisposable
    {
        private readonly RingBufferManager _owner;
        private readonly Guid _id;
        private bool _disposed;

        internal PinHandle(RingBufferManager owner, Guid id)
        {
            _owner = owner;
            _id = id;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _owner.ReleasePin(_id);
        }
    }

    public void RegisterActiveSegment(long index, string filePath, DateTimeOffset startUtc)
    {
        lock (_gate)
        {
            // Finalize any earlier active segment when the next segment appears.
            for (var i = 0; i < _segments.Count; i++)
            {
                var seg = _segments[i];
                if (!seg.IsFinalized && seg.Index < index)
                {
                    _segments[i] = seg with
                    {
                        EndUtc = startUtc > seg.StartUtc ? startUtc : seg.StartUtc.AddSeconds(2),
                        IsFinalized = true
                    };
                }
            }

            if (_segments.All(s => s.Index != index))
            {
                _segments.Add(new SegmentEntry(index, filePath, startUtc, startUtc.AddSeconds(2), false));
                _segments.Sort((a, b) => a.Index.CompareTo(b.Index));
            }
        }
    }

    public void FinalizeAll(DateTimeOffset endUtc)
    {
        lock (_gate)
        {
            for (var i = 0; i < _segments.Count; i++)
            {
                var seg = _segments[i];
                if (!seg.IsFinalized)
                {
                    var effectiveEnd = endUtc > seg.StartUtc ? endUtc : seg.StartUtc.AddSeconds(2);
                    _segments[i] = seg with { EndUtc = effectiveEnd, IsFinalized = true };
                }
            }
        }
    }

    public PinHandle PinRange(DateTimeOffset startUtc, DateTimeOffset endUtc)
    {
        var id = Guid.NewGuid();
        lock (_gate)
        {
            _pins[id] = new PinEntry { StartUtc = startUtc, EndUtc = endUtc };
        }
        return new PinHandle(this, id);
    }

    public PinHandle PinFrom(DateTimeOffset startUtc)
    {
        var id = Guid.NewGuid();
        lock (_gate)
        {
            _pins[id] = new PinEntry { StartUtc = startUtc, EndUtc = null };
        }
        return new PinHandle(this, id);
    }

    private void ReleasePin(Guid id)
    {
        lock (_gate)
        {
            _pins.Remove(id);
        }
    }

    public (IReadOnlyList<string> FilePaths, DateTimeOffset? FirstSegmentStartUtc) GetSegmentsForRange(
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        bool includeNonFinalized = false)
    {
        lock (_gate)
        {
            var matched = _segments
                .Where(s => (includeNonFinalized || s.IsFinalized) && s.EndUtc >= startUtc && s.StartUtc <= endUtc)
                .OrderBy(s => s.Index)
                .ToList();

            if (matched.Count == 0)
            {
                return ([], null);
            }

            var existingFiles = matched
                .Where(s => File.Exists(s.FilePath) && new FileInfo(s.FilePath).Length > 0)
                .ToList();

            if (existingFiles.Count == 0)
            {
                return ([], null);
            }

            return (existingFiles.Select(s => s.FilePath).ToList(), existingFiles[0].StartUtc);
        }
    }

    public bool IsEndCoveredByFinalizedSegment(DateTimeOffset endUtc)
    {
        lock (_gate)
        {
            return _segments.Any(s => s.IsFinalized && s.EndUtc >= endUtc);
        }
    }

    public double GetCurrentBufferedSeconds(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            if (_segments.Count == 0) return 0;
            var earliest = _segments[0].StartUtc;
            return Math.Max(0, (nowUtc - earliest).TotalSeconds);
        }
    }

    public IReadOnlyList<string> PruneExpiredSegments(DateTimeOffset nowUtc, TimeSpan retention)
    {
        var cutoff = nowUtc - retention;
        var deletedPaths = new List<string>();

        lock (_gate)
        {
            var toRemove = new List<SegmentEntry>();
            foreach (var seg in _segments)
            {
                if (!seg.IsFinalized || seg.EndUtc >= cutoff)
                {
                    continue;
                }

                var isPinned = _pins.Values.Any(pin =>
                    seg.EndUtc >= pin.StartUtc &&
                    (pin.EndUtc is null || seg.StartUtc <= pin.EndUtc.Value));

                if (!isPinned)
                {
                    toRemove.Add(seg);
                }
            }

            foreach (var seg in toRemove)
            {
                _segments.Remove(seg);
                TryDeleteFile(seg.FilePath);
                deletedPaths.Add(seg.FilePath);
            }
        }

        return deletedPaths;
    }

    public void ClearAll(bool deleteFiles = true)
    {
        lock (_gate)
        {
            if (deleteFiles)
            {
                foreach (var seg in _segments)
                {
                    TryDeleteFile(seg.FilePath);
                }
            }
            _segments.Clear();
            _pins.Clear();
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore transient lock; next prune pass cleans up.
        }
    }
}
