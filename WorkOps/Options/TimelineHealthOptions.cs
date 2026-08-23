namespace WorkOps.Options;

public sealed class TimelineHealthOptions
{
    public const string SectionName = "TimelineHealth";

    /// <summary>When false, board cards skip timeline colour coding.</summary>
    public bool Enabled { get; set; }

    /// <summary>Maximum delay percent still considered on schedule (default 5).</summary>
    public double GreenMaxDelayPercent { get; set; } = 5;

    /// <summary>Maximum delay percent before critical (default 15). Values above this are red.</summary>
    public double AmberMaxDelayPercent { get; set; } = 15;
}
