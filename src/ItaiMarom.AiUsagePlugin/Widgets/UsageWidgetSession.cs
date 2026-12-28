using MacroDeck.Sdk.Ui;
using MacroDeck.Ui.Model.Patches;
using MacroDeck.Ui.Model.Events;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;

namespace ItaiMarom.AiUsagePlugin.Widgets;

/// <summary>
/// Adapts a <see cref="UiView" /> to the session contract the host drives and forwards patches. A timer
/// tick lets age-relative text ("5m ago") refresh without any snapshot change.
/// </summary>
internal sealed class UsageWidgetSession : IUiSession, IAsyncDisposable
{
	private readonly UiView _view;
	private readonly IReadOnlyList<Action> _unsubscribe;
	private readonly CancellationTokenSource? _tickCancellation;
	private readonly Task? _tickTask;

	public UsageWidgetSession(
		UiView view,
		IReadOnlyList<Action>? unsubscribe = null,
		Action? tick = null,
		TimeSpan? tickInterval = null)
	{
		_view = view;
		_unsubscribe = unsubscribe ?? [];
		_view.Changed += OnChanged;
		_view.HandlerFaulted += OnHandlerFaulted;

		if (tick is not null && tickInterval is { } interval)
		{
			_tickCancellation = new CancellationTokenSource();
			_tickTask = RunTickAsync(tick, interval, _tickCancellation.Token);
		}
	}

	public event EventHandler? Changed;

	public event EventHandler<UiSessionFaultedEventArgs>? Faulted;

	public UiTree BuildTree()
	{
		return _view.Tree;
	}

	public IReadOnlyList<UiPatch> DrainPatches()
	{
		return _view.DrainPatches();
	}

	public void Dispatch(UiEvent uiEvent)
	{
		_view.Dispatch(uiEvent);
	}

	public void Dispatch(UiEvent uiEvent, IUiEventOrigin origin)
	{
		_ = origin;
		_view.Dispatch(uiEvent);
	}

	public async ValueTask DisposeAsync()
	{
		_view.Changed -= OnChanged;
		_view.HandlerFaulted -= OnHandlerFaulted;

		foreach (var unsubscribe in _unsubscribe)
		{
			unsubscribe();
		}

		if (_tickCancellation is not null)
		{
			await _tickCancellation.CancelAsync().ConfigureAwait(false);
			if (_tickTask is not null)
			{
				try
				{
					await _tickTask.ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
				}
			}

			_tickCancellation.Dispose();
		}

		_view.Dispose();
	}

	private static async Task RunTickAsync(Action tick, TimeSpan interval, CancellationToken cancellationToken)
	{
		using var timer = new PeriodicTimer(interval);
		try
		{
			while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
			{
				tick();
			}
		}
		catch (OperationCanceledException)
		{
		}
	}

	private void OnChanged(object? sender, EventArgs e)
	{
		Changed?.Invoke(this, EventArgs.Empty);
	}

	private void OnHandlerFaulted(object? sender, UiHandlerFaultEventArgs e)
	{
		Faulted?.Invoke(this, new UiSessionFaultedEventArgs(e.EventName, e.Exception));
	}
}
