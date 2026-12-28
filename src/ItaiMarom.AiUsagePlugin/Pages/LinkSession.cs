using ItaiMarom.AiUsagePlugin.Widgets;
using MacroDeck.Sdk.Ui;
using MacroDeck.Ui.Config;
using MacroDeck.Ui.Components;
using MacroDeck.Ui.Model.Events;
using MacroDeck.Ui.Model.Patches;
using MacroDeck.Ui.Runtime;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Model.Surfaces;

namespace ItaiMarom.AiUsagePlugin.Pages;

/// <summary>
/// Wraps a view session and gives buttons a way to reach the UI event origin: pressing a registered
/// link key opens its URL in the user's browser, and pressing a registered action key runs the handler
/// with the origin. Everything else is dispatched to the wrapped view unchanged.
/// </summary>
internal sealed class LinkSession : IUiSession, IAsyncDisposable
{
	private readonly UsageWidgetSession _inner;
	private readonly IReadOnlyDictionary<string, Uri> _links;
	private readonly IReadOnlyDictionary<string, Func<IUiEventOrigin, CancellationToken, Task>> _actions;

	public LinkSession(
		UiView view,
		IReadOnlyDictionary<string, Uri> links,
		IReadOnlyDictionary<string, Func<IUiEventOrigin, CancellationToken, Task>>? actions = null,
		IReadOnlyList<Action>? unsubscribe = null,
		Action? tick = null)
	{
		_links = links;
		_actions = actions ?? new Dictionary<string, Func<IUiEventOrigin, CancellationToken, Task>>();
		_inner = new UsageWidgetSession(view, unsubscribe, tick, tick is null ? null : TimeSpan.FromSeconds(30));
	}

	public event EventHandler? Changed
	{
		add => _inner.Changed += value;
		remove => _inner.Changed -= value;
	}

	public event EventHandler<UiSessionFaultedEventArgs>? Faulted
	{
		add => _inner.Faulted += value;
		remove => _inner.Faulted -= value;
	}

	public UiTree BuildTree() => _inner.BuildTree();

	public IReadOnlyList<UiPatch> DrainPatches() => _inner.DrainPatches();

	public void Dispatch(UiEvent uiEvent)
	{
		_inner.Dispatch(uiEvent);
	}

	public void Dispatch(UiEvent uiEvent, IUiEventOrigin origin)
	{
		if (uiEvent.Name is UiConfigEvents.Activate or UiComponentEvents.Press or UiComponentEvents.Tap)
		{
			foreach (var pair in _links)
			{
				if (uiEvent.NodeId.EndsWith(pair.Key, StringComparison.Ordinal))
				{
					_ = OpenAsync(origin, pair.Value);
					return;
				}
			}

			foreach (var pair in _actions)
			{
				if (uiEvent.NodeId.EndsWith(pair.Key, StringComparison.Ordinal))
				{
					_ = RunAsync(origin, pair.Value);
					return;
				}
			}
		}

		_inner.Dispatch(uiEvent, origin);
	}

	public ValueTask DisposeAsync()
	{
		return _inner.DisposeAsync();
	}

	private static async Task OpenAsync(IUiEventOrigin origin, Uri uri)
	{
		try
		{
			await origin.OpenUrlAsync(uri, CancellationToken.None).ConfigureAwait(false);
		}
		catch (Exception)
		{
			// The screen may have gone away between the press and the browser.
		}
	}

	private static async Task RunAsync(IUiEventOrigin origin, Func<IUiEventOrigin, CancellationToken, Task> action)
	{
		try
		{
			await action(origin, CancellationToken.None).ConfigureAwait(false);
		}
		catch (Exception)
		{
			// A modal that cannot open is reported by the action itself; a closed screen needs nothing.
		}
	}
}
