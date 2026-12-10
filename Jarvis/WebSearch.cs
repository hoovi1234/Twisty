using System;
using System.Collections;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Twisty.Config;
using UnityEngine.Networking;

namespace Twisty.Jarvis;

/// <summary>
/// Web search for Jarvis. Providers: Tavily or Brave (with an API key), a SearXNG server (its URL), or, with no key,
/// Wikipedia plus DuckDuckGo's instant answers (both keyless official APIs; good for facts, not for news).
/// Only the search query is sent. Results come back as short plain text for the AI.
/// </summary>
internal static class WebSearch
{
    private const int TimeoutSeconds = 15;
    private const int MaxChars = 2500;
    private const string UserAgent = "Twisty/1 (Gorilla Tag mod; +https://github.com/hoovi1234/Twisty)";
    private static readonly Regex s_tags = new("<[^>]+>", RegexOptions.Compiled);

    /// <summary>Which provider a search would use right now, for the desktop window.</summary>
    internal static string Provider
    {
        get
        {
            string p = (Settings.JarvisSearchProvider?.Value ?? "auto").Trim().ToLowerInvariant();
            if (p != "auto")
                return p;
            string key = (Settings.JarvisSearchKey?.Value ?? "").Trim();
            if (key.StartsWith("tvly-", StringComparison.Ordinal))
                return "tavily";
            if (key.Length > 0)
                return "brave";
            return string.IsNullOrWhiteSpace(Settings.JarvisSearchUrl?.Value) ? "wikipedia" : "searxng";
        }
    }

    internal static IEnumerator Search(string query, Action<string> done)
    {
        query = (query ?? "").Trim();
        if (query.Length == 0)
        {
            done("Empty search.");
            yield break;
        }
        string key = (Settings.JarvisSearchKey?.Value ?? "").Trim();
        switch (Provider)
        {
            case "tavily":
                yield return Tavily(query, key, done);
                break;
            case "brave":
                yield return Brave(query, key, done);
                break;
            case "searxng":
                yield return Searx(query, (Settings.JarvisSearchUrl?.Value ?? "").Trim().TrimEnd('/'), done);
                break;
            default:
                yield return Keyless(query, done);
                break;
        }
    }

    private static IEnumerator Tavily(string query, string key, Action<string> done)
    {
        var body = new JObject { ["query"] = query, ["max_results"] = 5, ["include_answer"] = true };
        using UnityWebRequest req = Post("https://api.tavily.com/search", body);
        req.SetRequestHeader("Authorization", "Bearer " + key);
        yield return req.SendWebRequest();
        if (!Ok(req, "Tavily", done, out JObject? json))
            yield break;
        var sb = new StringBuilder();
        string? answer = (string?)json!["answer"];
        if (!string.IsNullOrWhiteSpace(answer))
            sb.Append("Summary: ").AppendLine(answer);
        AppendResults(sb, json["results"] as JArray, "title", "content", "url");
        done(Finish(sb, query));
    }

    private static IEnumerator Brave(string query, string key, Action<string> done)
    {
        using UnityWebRequest req = Get("https://api.search.brave.com/res/v1/web/search?count=5&q=" + Uri.EscapeDataString(query));
        req.SetRequestHeader("X-Subscription-Token", key);
        yield return req.SendWebRequest();
        if (!Ok(req, "Brave", done, out JObject? json))
            yield break;
        var sb = new StringBuilder();
        AppendResults(sb, json!["web"]?["results"] as JArray, "title", "description", "url");
        done(Finish(sb, query));
    }

    private static IEnumerator Searx(string query, string baseUrl, Action<string> done)
    {
        using UnityWebRequest req = Get(baseUrl + "/search?format=json&q=" + Uri.EscapeDataString(query));
        yield return req.SendWebRequest();
        if (!Ok(req, "SearXNG", done, out JObject? json))
            yield break;
        var sb = new StringBuilder();
        AppendResults(sb, json!["results"] as JArray, "title", "content", "url");
        done(Finish(sb, query));
    }

    /// <summary>DuckDuckGo instant answer plus the top Wikipedia articles with their summaries.</summary>
    private static IEnumerator Keyless(string query, Action<string> done)
    {
        var sb = new StringBuilder();
        string q = Uri.EscapeDataString(query);

        using (UnityWebRequest ddg = Get("https://api.duckduckgo.com/?format=json&no_html=1&skip_disambig=1&q=" + q))
        {
            yield return ddg.SendWebRequest();
            if (ddg.result == UnityWebRequest.Result.Success && TryParse(ddg.downloadHandler.text, out JObject? json))
            {
                string answer = ((string?)json!["Answer"] ?? "").Trim();
                string abs = ((string?)json["AbstractText"] ?? "").Trim();
                if (answer.Length > 0)
                    sb.Append("Instant answer: ").AppendLine(answer);
                if (abs.Length > 0)
                    sb.Append("Summary (").Append((string?)json["AbstractSource"] ?? "web").Append("): ").AppendLine(abs);
            }
        }

        string? topTitle = null;
        using (UnityWebRequest wiki = Get("https://en.wikipedia.org/w/api.php?action=query&list=search&format=json&utf8=1&srlimit=3&srsearch=" + q))
        {
            yield return wiki.SendWebRequest();
            if (wiki.result == UnityWebRequest.Result.Success && TryParse(wiki.downloadHandler.text, out JObject? json)
                && json!["query"]?["search"] is JArray hits)
            {
                foreach (JToken hit in hits)
                {
                    string title = (string?)hit["title"] ?? "";
                    topTitle ??= title;
                    sb.Append("- Wikipedia: ").Append(title).Append(": ").AppendLine(Plain((string?)hit["snippet"] ?? ""));
                }
            }
        }

        if (topTitle != null)
        {
            using UnityWebRequest page = Get("https://en.wikipedia.org/api/rest_v1/page/summary/" + Uri.EscapeDataString(topTitle.Replace(' ', '_')));
            yield return page.SendWebRequest();
            if (page.result == UnityWebRequest.Result.Success && TryParse(page.downloadHandler.text, out JObject? json))
            {
                string extract = ((string?)json!["extract"] ?? "").Trim();
                if (extract.Length > 0)
                    sb.Append("Wikipedia summary of ").Append(topTitle).Append(": ").AppendLine(extract);
            }
        }

        if (sb.Length == 0)
            sb.Append("No results. (Keyless search covers Wikipedia and instant answers only; add a Tavily or Brave key for full web search.)");
        done(Finish(sb, query));
    }

    // ------------------------------------------------------------------ helpers

    private static UnityWebRequest Get(string url)
    {
        var req = UnityWebRequest.Get(url);
        req.timeout = TimeoutSeconds;
        req.SetRequestHeader("Accept", "application/json");
        req.SetRequestHeader("User-Agent", UserAgent);
        return req;
    }

    private static UnityWebRequest Post(string url, JObject body)
    {
        var req = new UnityWebRequest(url, "POST")
        {
            uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body.ToString(Newtonsoft.Json.Formatting.None))),
            downloadHandler = new DownloadHandlerBuffer(),
            timeout = TimeoutSeconds,
        };
        req.SetRequestHeader("Content-Type", "application/json");
        req.SetRequestHeader("User-Agent", UserAgent);
        return req;
    }

    private static bool Ok(UnityWebRequest req, string name, Action<string> done, out JObject? json)
    {
        json = null;
        string text = req.downloadHandler != null ? req.downloadHandler.text ?? "" : "";
        if (req.result != UnityWebRequest.Result.Success)
        {
            done(name + " search failed (" + (req.responseCode > 0 ? "HTTP " + req.responseCode : req.error) + ").");
            return false;
        }
        if (!TryParse(text, out json))
        {
            done(name + " returned something that isn't JSON.");
            return false;
        }
        return true;
    }

    private static bool TryParse(string text, out JObject? json)
    {
        try
        {
            json = JObject.Parse(text);
            return true;
        }
        catch (Exception)
        {
            json = null;
            return false;
        }
    }

    private static void AppendResults(StringBuilder sb, JArray? results, string title, string text, string url)
    {
        if (results == null)
            return;
        int n = 0;
        foreach (JToken r in results)
        {
            if (n++ == 5)
                break;
            sb.Append("- ").Append(Plain((string?)r[title] ?? "")).Append(": ").Append(Plain((string?)r[text] ?? ""))
              .Append(" (").Append((string?)r[url] ?? "").AppendLine(")");
        }
    }

    private static string Plain(string html) => System.Net.WebUtility.HtmlDecode(s_tags.Replace(html, "")).Trim();

    private static string Finish(StringBuilder sb, string query)
    {
        if (sb.Length == 0)
            return "No results for \"" + query + "\".";
        string s = sb.ToString();
        return s.Length > MaxChars ? s.Substring(0, MaxChars) + "..." : s;
    }
}
