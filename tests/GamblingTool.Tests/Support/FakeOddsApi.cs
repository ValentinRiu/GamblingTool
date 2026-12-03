using System.Net;
using System.Text;
using System.Web;

namespace GamblingTool.Tests.Support;

/// <summary>
/// Fake HTTP transport for The Odds API. Replays JSON bodies registered per path and records every request.
/// Unregistered /events paths answer [] (no event in the window); any other unregistered path fails the test.
/// Answers carry the quota headers the real API sends.
/// </summary>
internal sealed class FakeOddsApi : HttpMessageHandler
{
    private readonly Dictionary<string, (HttpStatusCode Status, string Body)> _routes = new();
    private int _used;

    public List<Uri> Requests { get; } = [];

    public int MonthlyQuota { get; set; } = 500;

    /// <summary>Awaited before each request is answered (to hold a pass in flight).</summary>
    public Func<Task>? OnRequest { get; set; }

    public static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "TheOddsApi", name));

    /// <summary>Registers (or replaces) the answer for a path such as "/v4/sports/soccer_epl/odds".</summary>
    public FakeOddsApi Answer(string path, string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        _routes[path] = (status, body);
        return this;
    }

    public FakeOddsApi AnswerFixture(string path, string fixtureName) => Answer(path, Fixture(fixtureName));

    /// <summary>The standard scenario: sports.json, Ligue 1 and EPL with events, morning odds.</summary>
    public static FakeOddsApi StandardMorning() => new FakeOddsApi()
        .AnswerFixture("/v4/sports/", "sports.json")
        .AnswerFixture("/v4/sports/soccer_france_ligue_one/events", "events_soccer_france_ligue_one.json")
        .AnswerFixture("/v4/sports/soccer_france_ligue_one/odds", "odds_soccer_france_ligue_one_morning.json")
        .AnswerFixture("/v4/sports/soccer_epl/events", "events_soccer_epl.json")
        .AnswerFixture("/v4/sports/soccer_epl/odds", "odds_soccer_epl.json");

    /// <summary>Later passes find no new event to capture (the morning events have already been stored).</summary>
    public FakeOddsApi NoNewEvents()
    {
        foreach (var path in _routes.Keys.Where(p => p.EndsWith("/events", StringComparison.Ordinal) ||
                                                     p.EndsWith("/odds", StringComparison.Ordinal)).ToList())
        {
            _routes[path] = (HttpStatusCode.OK, "[]");
        }
        return this;
    }

    public IEnumerable<Uri> RequestsTo(string path) => Requests.Where(r => r.AbsolutePath == path);

    public static string Query(Uri uri, string name) => HttpUtility.ParseQueryString(uri.Query)[name] ?? "";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (OnRequest is { } onRequest)
        {
            await onRequest();
        }
        var uri = request.RequestUri!;
        Requests.Add(uri);
        var path = uri.AbsolutePath;

        (HttpStatusCode Status, string Body) answer;
        if (_routes.TryGetValue(path, out var registered))
        {
            answer = registered;
        }
        else if (path.StartsWith("/v4/sports/", StringComparison.Ordinal) && path.EndsWith("/events", StringComparison.Ordinal))
        {
            answer = (HttpStatusCode.OK, "[]");
        }
        else
        {
            throw new InvalidOperationException($"Unexpected call to The Odds API: {path}");
        }

        var cost = path.EndsWith("/odds", StringComparison.Ordinal) && answer.Body.Trim() != "[]" ? 1
            : path.EndsWith("/scores", StringComparison.Ordinal) ? 2
            : 0;
        _used += cost;

        var response = new HttpResponseMessage(answer.Status)
        {
            Content = new StringContent(answer.Body, Encoding.UTF8, "application/json"),
            RequestMessage = request,
        };
        response.Headers.Add("x-requests-used", _used.ToString());
        response.Headers.Add("x-requests-remaining", (MonthlyQuota - _used).ToString());
        response.Headers.Add("x-requests-last", cost.ToString());
        return response;
    }
}
