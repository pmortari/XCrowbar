using System.Text.RegularExpressions;

namespace XCrowbar;

internal static class ProfileNames
{
    // Steam writes each user block and each key/value pair on separate lines.
    static readonly Regex User = new(@"^""(\d{17})""$");
    static readonly Regex Persona = new(@"^""PersonaName""\s+""((?:[^""\\]|\\.)*)""$");

    public static Dictionary<ulong, string> Read(string path)
    {
        var names = new Dictionary<ulong, string>();
        try
        {
            ulong pending = 0, current = 0;
            int depth = 0;
            foreach (var raw in File.ReadLines(path))
            {
                string line = raw.Trim();
                if (line == "{")
                {
                    if (++depth == 2) current = pending;
                    pending = 0;
                }
                else if (line == "}")
                {
                    if (depth-- == 2) current = 0;
                    pending = 0;
                }
                else if (depth == 1)
                    ulong.TryParse(User.Match(line).Groups[1].Value, out pending);
                else if (depth == 2 && current != 0 && Persona.Match(line) is { Success: true } match)
                {
                    string name = match.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\").Trim();
                    if (name.Length > 0) names[current] = name;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Profile metadata is optional. Keep userdata folders selectable.
            return [];
        }
        return names;
    }
}