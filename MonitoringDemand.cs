namespace MeuFPS;

// Only the periodic UI sampler uses this policy. Safety checks run independently.
internal readonly record struct MonitoringDemand(bool Sensors, bool Processes, bool Metadata)
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    internal static MonitoringDemand For(bool active, bool panel, bool processTab, bool selected) =>
        active ? new(panel, processTab || selected, processTab) : default;

    internal MonitoringDemand ChangesSince(MonitoringDemand previous) =>
        new(Sensors && !previous.Sensors, Processes && (!previous.Processes || Metadata && !previous.Metadata),
            Metadata && !previous.Metadata);
}
