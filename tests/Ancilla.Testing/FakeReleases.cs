using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Ancilla.Core;

namespace Ancilla.Testing;

/// <summary>
/// A fake of the GitHub Releases API, answering <see cref="ReleaseFeed.Endpoint"/> in its real shape
/// (snake_case, with fields Ancilla doesn't read) with made-up releases. Nothing leaves the process.
/// </summary>
public sealed class FakeReleases
{
    private readonly ConcurrentQueue<HttpRequestMessage> _requests = new();

    public sealed record Release(string Tag, bool PreRelease = false, bool Draft = false, string? Notes = null, string? Name = null, string? Page = null);

    /// <summary>The releases listed, newest first as GitHub lists them.</summary>
    public List<Release> Releases { get; } = [];

    /// <summary>Answer every request with this status instead (403 for a rate limit, say). Null answers normally.</summary>
    public HttpStatusCode? Status { get; set; }

    /// <summary>Answer with this body as it is, for a response Ancilla shouldn't understand.</summary>
    public string? Body { get; set; }

    /// <summary>While set, answers wait until it completes, so a test can overlap requests.</summary>
    public TaskCompletionSource? Hold { get; set; }

    /// <summary>Throw as if offline.</summary>
    public bool Offline { get; set; }

    public IReadOnlyCollection<HttpRequestMessage> Requests => _requests;

    public FakeReleases Add(string tag, bool preRelease = false, string? notes = null)
    {
        Releases.Add(new(tag, preRelease, Notes: notes ?? $"Spartans never die. ({tag})"));
        return this;
    }

    public HttpClient CreateClient() => new(new Handler(this));

    public IHttpClientFactory Factory => new ClientFactory(this);

    private sealed class ClientFactory(FakeReleases fake) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => fake.CreateClient();
    }

    private sealed class Handler(FakeReleases fake) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Yield();
            fake._requests.Enqueue(request);
            if (fake.Hold is { } hold) await hold.Task.WaitAsync(ct);
            if (fake.Offline) throw new HttpRequestException("No such host is known.");
            if (fake.Status is { } status) return new HttpResponseMessage(status);
            if (request.RequestUri != ReleaseFeed.Endpoint) return new HttpResponseMessage(HttpStatusCode.NotFound);
            var body = fake.Body ?? JsonSerializer.Serialize(fake.Releases.Select((r, i) => new Dictionary<string, object?>
            {
                ["url"] = $"https://api.github.com/repos/{ReleaseFeed.Repository}/releases/{1000 + i}",
                ["html_url"] = r.Page ?? $"https://github.com/{ReleaseFeed.Repository}/releases/tag/{r.Tag}",
                ["id"] = 1000 + i,
                ["tag_name"] = r.Tag,
                ["target_commitish"] = "main",
                ["name"] = r.Name ?? $"Ancilla {r.Tag.TrimStart('v')}",
                ["draft"] = r.Draft,
                ["prerelease"] = r.PreRelease,
                ["created_at"] = "2026-11-01T09:00:00Z",
                ["published_at"] = r.Draft ? null : "2026-11-01T09:05:00Z",
                ["assets"] = Array.Empty<object>(),
                ["body"] = r.Notes,
            }));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
