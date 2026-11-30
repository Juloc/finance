namespace Finance.Export;

/// <summary>
/// The limits of the export and of its restore (ARCHITECTURE 18.3, 18.4), in one place so a test can narrow them and a reader finds them together. The ZIP's are those of section 5 for a file that holds a person's whole
/// data: an end record read first, at most <see cref="MaxEntries"/> entries (the pictures), <see cref="MaxUnpacked"/> unpacked, a ratio of <see cref="MaxRatio"/>:1 per entry, no ZIP64.
/// </summary>
public sealed record ExportLimits
{
    /// <summary>Exports per person and hour; one at a time per person besides.</summary>
    public int PerHour { get; init; } = 3;

    /// <summary>How long the snapshot of an export may stay open: a longer one is cut (<c>export.too_slow</c>) and has no manifest, so no reader takes it for complete.</summary>
    public TimeSpan MaxExport { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How old the proof of "it is me" may be for an export: the base offers a five-minute window only, so this app asks for the younger one itself until the base can say "this once".</summary>
    public TimeSpan FreshProof { get; init; } = TimeSpan.FromSeconds(60);

    public long MaxUpload { get; init; } = 256L * 1024 * 1024;
    public int MaxEntries { get; init; } = 5_000;
    public long MaxUnpacked { get; init; } = 1024L * 1024 * 1024;
    public int MaxRatio { get; init; } = 100;

    /// <summary>The longest line of a data file (a booking is under 2 KB): a file that has none is read no further, so one line can never be the whole memory.</summary>
    public int MaxLine { get; init; } = 256 * 1024;

    public int MaxManifest { get; init; } = 1024 * 1024;

    /// <summary>The most rows one restore takes, all kinds together (a person of this app has about 100 000 bookings; the import's own limit per file is the same).</summary>
    public long MaxRows { get; init; } = 500_000;

    /// <summary>Restores per person and hour, the dry runs included: each one runs the whole restore.</summary>
    public int RestoresPerHour { get; init; } = 10;

    /// <summary>How long one restore, plan or apply, may run before it is cut and rolled back, and the longest one statement of it.</summary>
    public TimeSpan MaxRestore { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan MaxStatement { get; init; } = TimeSpan.FromSeconds(60);
}
