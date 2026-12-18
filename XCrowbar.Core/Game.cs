using System.Security.Cryptography;
using System.Text;

namespace XCrowbar;

public sealed record Game(string Title, string AppId, string ProcessName, string? Helper,
    string? Icon, string? StoreId, bool Classified)
{
    public string Key => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppId.ToUpperInvariant())));
    public string Options => "--launch " + Key;
    public string Source => Helper != null ? "Xbox" : Classified ? "Microsoft Store" : "Other packaged app";
}

public sealed record Catalog(IReadOnlyList<Game> Games, IReadOnlyList<string> Warnings);
