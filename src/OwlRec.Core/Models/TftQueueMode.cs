namespace OwlRec.Core.Models;

// Riot's exact standard queues; tutorial, test, Double Up, and event queues
// are not interchangeable. https://static.developer.riotgames.com/docs/lol/queues.json
internal static class TftQueueMode
{
    internal static string? FromRiotQueue(int queueId) => queueId switch
    {
        1090 => "normal",
        1100 => "ranked",
        _ => null,
    };

    internal static string? Known(string? label) => label is "normal" or "ranked" ? label : null;
}
