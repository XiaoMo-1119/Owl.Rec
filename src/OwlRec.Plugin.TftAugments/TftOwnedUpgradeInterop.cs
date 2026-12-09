using System.Reflection;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

/// <summary>Optional sidecar; independent plugin binaries also load against older host contracts.</summary>
internal static class TftOwnedUpgradeInterop
{
    private static readonly PropertyInfo? WriteProperty = typeof(DetectedGameEvent).GetProperty("TftOwnedUpgrade");
    private static readonly ConstructorInfo? WriteConstructor = WriteProperty?.PropertyType
        .GetConstructor([typeof(string), typeof(int), typeof(string)]);
    private static readonly PropertyInfo? ReadProperty = typeof(TimelineEvent).GetProperty("TftOwnedUpgrade");
    private static readonly PropertyInfo? Unit = ReadProperty?.PropertyType.GetProperty("UnitName");
    private static readonly PropertyInfo? Stars = ReadProperty?.PropertyType.GetProperty("StarLevel");
    private static readonly PropertyInfo? Source = ReadProperty?.PropertyType.GetProperty("Source");

    internal static void Write(DetectedGameEvent ev, string unit, int stars, string source)
    {
        if (WriteProperty is { CanWrite: true } property && WriteConstructor is { } ctor)
            property.SetValue(ev, ctor.Invoke([unit, stars, source]));
    }

    internal static string? ReadNamedTwoStar(TimelineEvent ev)
    {
        if (ev.EventType != TimelineEventType.Multikill || ReadProperty?.GetValue(ev) is not { } owned ||
            Stars?.GetValue(owned) is not 2 ||
            Source?.GetValue(owned) is not ("ownedLog" or "ownedHudFeed"))
            return null;
        return Unit?.GetValue(owned) is string name && !string.IsNullOrWhiteSpace(name) && name.Length <= 24 ? name : null;
    }
}
