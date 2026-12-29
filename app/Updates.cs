// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fernlight;

/// <summary>Asks GitHub whether there is a newer version. Fernlight only tells about it; getting it is up to the user.</summary>
static class Updates
{
    public const string Page = "https://github.com/fernlightapp/fernlight/releases/latest";

    /// <summary>Where to ask. Tests never ask GitHub.</summary>
    static readonly string? Address = App.Testing ? Environment.GetEnvironmentVariable("FERNLIGHT_UPDATES")
        : "https://api.github.com/repos/fernlightapp/fernlight/releases/latest";

    sealed record Release([property: JsonPropertyName("tag_name")] string? Tag);

    public static Version Current { get; } = Short(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0));

    /// <summary>Whether GitHub answered, and the newer version if there is one.</summary>
    public static async Task<(bool Answered, Version? Newer)> AskAsync()
    {
        if (Address == null) return (true, null);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1 << 20 };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Fernlight");  // GitHub refuses requests without a name
            var release = JsonSerializer.Deserialize<Release>(await http.GetStringAsync(Address));
            bool known = Version.TryParse(release?.Tag?.TrimStart('v', 'V'), out var latest);
            return (true, known && Short(latest!) > Current ? Short(latest!) : null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException) { return (false, null); }
    }

    static Version Short(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}
