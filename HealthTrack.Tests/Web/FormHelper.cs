using System.Net;
using System.Text.RegularExpressions;

namespace HealthTrack.Tests.Web;

/// <summary>Helpers to read the antiforgery token from a page, post a form with it and inspect the result.</summary>
public static partial class FormHelper
{
    [GeneratedRegex("<input[^>]*name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    /// <summary>GETs the page (which also stores the antiforgery cookie in the client) and returns its form token.</summary>
    public static async Task<string> GetTokenAsync(HttpClient client, string url)
    {
        var html = await (await client.GetAsync(url)).Content.ReadAsStringAsync();
        var match = TokenPattern().Match(html);
        Assert.IsTrue(match.Success, $"No antiforgery token found on {url}.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    /// <summary>Posts the fields to postUrl with a token fetched from tokenPageUrl; withToken=false omits it.</summary>
    public static async Task<HttpResponseMessage> PostFormAsync(
        HttpClient client, string tokenPageUrl, string postUrl,
        IEnumerable<KeyValuePair<string, string>> fields, bool withToken = true)
    {
        var all = fields.ToList();
        if (withToken)
        {
            all.Add(new("__RequestVerificationToken", await GetTokenAsync(client, tokenPageUrl)));
        }

        return await client.PostAsync(postUrl, new FormUrlEncodedContent(all));
    }

    /// <summary>True when the response sets a non-empty Identity authentication cookie.</summary>
    public static bool SetsAuthCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
        && values.Any(v => v.StartsWith(".AspNetCore.Identity.Application=", StringComparison.Ordinal) && !v.Contains("=;"));

    /// <summary>True when the validation span for the field carries an error message.</summary>
    public static bool HasFieldError(string html, string field) =>
        Regex.IsMatch(html, $"<span[^>]*field-validation-error[^>]*data-valmsg-for=\"{field}\"[^>]*>[^<]+</span>");
}
