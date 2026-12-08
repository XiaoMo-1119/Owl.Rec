using System.Text.Json;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

internal sealed class TftAugmentCatalog(string path)
{
    // Set 19.1 is the first recording layout supported by the review module.
    private const string DataDragonBuild = "16.23.1";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly string[] Locales = ["zh_TW", "zh_CN", "en_US"];
    private readonly SemaphoreSlim _installGate = new(1, 1);

    internal sealed record Card(string Id, string Name, string? Description, string Locale);

    public bool IsInstalled => File.Exists(path);

    public async Task InstallAsync(CancellationToken ct = default)
    {
        await _installGate.WaitAsync(ct);
        try
        {
            if (IsInstalled) return;
            var cards = (await Task.WhenAll(Locales.Select(locale => DownloadAsync(locale, ct))))
                .SelectMany(list => list).ToArray();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var stagingPath = path + ".download";
            try
            {
                await File.WriteAllTextAsync(stagingPath, JsonSerializer.Serialize(cards, OwlJsonOptions.Default), ct);
                File.Move(stagingPath, path, overwrite: true);
            }
            finally
            {
                File.Delete(stagingPath);
            }
        }
        finally
        {
            _installGate.Release();
        }
    }

    public async Task RemoveAsync()
    {
        await _installGate.WaitAsync();
        try { File.Delete(path); }
        finally { _installGate.Release(); }
    }

    public async Task<Card[]> LoadAsync(CancellationToken ct) =>
        JsonSerializer.Deserialize<Card[]>(await File.ReadAllTextAsync(path, ct), OwlJsonOptions.Default) ?? [];

    internal static string Normalize(string text) =>
        string.Concat(text.Normalize(System.Text.NormalizationForm.FormKC)
            .Where(character => char.IsLetterOrDigit(character) || character == '+')).ToLowerInvariant();

    private static async Task<List<Card>> DownloadAsync(string locale, CancellationToken ct)
    {
        var json = await Http.GetStringAsync(
            $"https://ddragon.leagueoflegends.com/cdn/{DataDragonBuild}/data/{locale}/tft-augments.json", ct);
        using var document = JsonDocument.Parse(json);
        var cards = new List<Card>();
        foreach (var entry in document.RootElement.GetProperty("data").EnumerateObject())
        {
            var data = entry.Value;
            var name = data.GetProperty("name").GetString();
            if (string.IsNullOrWhiteSpace(name)) continue;
            var id = data.GetProperty("id").GetString() ?? entry.Name;
            var description = data.TryGetProperty("description", out var desc) ? desc.GetString() : null;
            if (description is not null)
                description = System.Net.WebUtility.HtmlDecode(Regex.Replace(description, "<[^>]+>", " ")).Trim();
            cards.Add(new Card(id, name, description, locale));
        }
        if (cards.Count == 0) throw new InvalidDataException("Empty TFT augment catalog.");
        return cards;
    }
}
