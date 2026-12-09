namespace OwlRec.Core.Games;

/// <summary>Bounded input decoding for cancelled-on-capture postgame OCR only.</summary>
internal static class TftPostgameDecodePolicy
{
    internal static string InputThreads => ForProcessorCount(Environment.ProcessorCount);
    internal static string ForProcessorCount(int available) => available >= 8 ? "2" : "1";
}
