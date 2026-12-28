using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using Serilog;

namespace ItaiMarom.AiUsagePlugin.Services;

/// <summary>
/// Polls official Statuspage-compatible status feeds: the generic connector's optional status feed URL, or
/// the verified built-in feed a provider descriptor declares. Connections without a feed stay Unknown;
/// nothing is guessed.
/// </summary>
internal sealed class ProviderStatusService : IAsyncDisposable
{
	public static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(5);

	private readonly ProviderStatusStore _store;
	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;
	private readonly ILogger _logger;
	private readonly ProviderRegistry? _providers;
	private readonly object _gate = new();
	private readonly Dictionary<Guid, FeedState> _feeds = [];

	public ProviderStatusService(
		ProviderStatusStore store,
		IHttpClientFactory httpClientFactory,
		TimeProvider time,
		ILogger logger,
		ProviderRegistry? providers = null)
	{
		_store = store;
		_httpClientFactory = httpClientFactory;
		_time = time;
		_logger = logger.ForContext<ProviderStatusService>();
		_providers = providers;
	}

	/// <summary>The explicit status feed URL a connection declares, if it is a valid HTTPS (or loopback HTTP) URL.</summary>
	public static Uri? FeedUriOf(ProviderConnection connection)
	{
		return ParseFeedUri(connection.Setting(GenericKeys.StatusFeedUrl), allowLoopbackHttp: true);
	}

	/// <summary>
	/// The feed a connection uses: its explicit status feed setting first, otherwise the verified built-in
	/// Statuspage feed its provider descriptor declares.
	/// </summary>
	public static Uri? FeedUriOf(ProviderConnection connection, ProviderRegistry? providers)
	{
		if (FeedUriOf(connection) is { } explicitFeed)
		{
			return explicitFeed;
		}

		return providers?.FindDescriptor(connection.ProviderId)?.StatusFeedUrl is { } builtIn
			? ParseFeedUri(builtIn, allowLoopbackHttp: false)
			: null;
	}

	private static Uri? ParseFeedUri(string? raw, bool allowLoopbackHttp)
	{
		var trimmed = raw?.Trim();
		if (string.IsNullOrEmpty(trimmed) || !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
		{
			return null;
		}

		var host = uri.Host;
		var loopback = uri.IsLoopback ||
			host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
			host.Equals("127.0.0.1", StringComparison.Ordinal) ||
			host.Equals("[::1]", StringComparison.Ordinal);
		if (!(uri.Scheme == Uri.UriSchemeHttps || (allowLoopbackHttp && uri.Scheme == Uri.UriSchemeHttp && loopback)) ||
			!string.IsNullOrEmpty(uri.UserInfo))
		{
			return null;
		}

		return uri;
	}

	public static string PageUrlOf(Uri feedUri)
	{
		var path = feedUri.AbsolutePath;
		var marker = path.IndexOf("/api/", StringComparison.OrdinalIgnoreCase);
		var root = marker >= 0 ? path[..marker] : "/";
		return feedUri.GetLeftPart(UriPartial.Authority) + (root.EndsWith('/') ? root : root + "/");
	}

	public void Configure(IReadOnlyList<ProviderConnection> connections)
	{
		var toStop = new List<FeedState>();
		var toStart = new List<FeedState>();
		var removed = new List<Guid>();

		lock (_gate)
		{
			var wanted = new Dictionary<Guid, (Uri Feed, string Page)>();
			foreach (var connection in connections)
			{
				if (FeedUriOf(connection, _providers) is { } feed)
				{
					wanted[connection.Id] = (feed, PageUrlOf(feed));
				}
			}

			foreach (var (id, state) in _feeds.ToList())
			{
				if (!wanted.TryGetValue(id, out var next) || next.Feed != state.Feed)
				{
					_feeds.Remove(id);
					toStop.Add(state);
					if (!wanted.ContainsKey(id))
					{
						removed.Add(id);
					}
				}
			}

			foreach (var (id, value) in wanted)
			{
				if (_feeds.ContainsKey(id))
				{
					continue;
				}

				var state = new FeedState(id, value.Feed, value.Page);
				_feeds[id] = state;
				toStart.Add(state);
			}
		}

		foreach (var state in toStop)
		{
			state.Cancellation.Cancel();
		}

		foreach (var id in removed)
		{
			_store.Remove(id);
		}

		foreach (var state in toStart)
		{
			_store.Set(ProviderStatusSnapshot.Unknown(_time.GetUtcNow(), state.PageUrl), state.ConnectionId);
			state.Loop = Task.Run(() => RunAsync(state));
		}
	}

	public async Task StopAsync()
	{
		List<FeedState> states;
		lock (_gate)
		{
			states = [.. _feeds.Values];
			_feeds.Clear();
		}

		foreach (var state in states)
		{
			state.Cancellation.Cancel();
		}

		foreach (var state in states)
		{
			if (state.Loop is { } loop)
			{
				try
				{
					await loop.ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
				}
			}

			state.Cancellation.Dispose();
		}
	}

	public async ValueTask DisposeAsync()
	{
		await StopAsync().ConfigureAwait(false);
	}

	private async Task RunAsync(FeedState state)
	{
		var cancellationToken = state.Cancellation.Token;
		try
		{
			using var timer = new PeriodicTimer(PollInterval, _time);
			do
			{
				await FetchAsync(state, cancellationToken).ConfigureAwait(false);
			}
			while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
		}
		catch (OperationCanceledException)
		{
		}
	}

	private async Task FetchAsync(FeedState state, CancellationToken cancellationToken)
	{
		try
		{
			var snapshot = await StatuspageStatusFeed
				.FetchAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), state.Feed, state.PageUrl, _time, cancellationToken)
				.ConfigureAwait(false);
			_store.Set(snapshot, state.ConnectionId);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception exception)
		{
			_logger.Debug("Status feed for {ConnectionId} failed: {Reason}.", state.ConnectionId, exception.Message);
			_store.Set(ProviderStatusSnapshot.Unknown(_time.GetUtcNow(), state.PageUrl), state.ConnectionId);
		}
	}

	private sealed class FeedState(Guid connectionId, Uri feed, string pageUrl)
	{
		public Guid ConnectionId { get; } = connectionId;

		public Uri Feed { get; } = feed;

		public string PageUrl { get; } = pageUrl;

		public CancellationTokenSource Cancellation { get; } = new();

		public Task? Loop { get; set; }
	}
}
