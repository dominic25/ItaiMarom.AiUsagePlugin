using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using ItaiMarom.AiUsagePlugin.Widgets;
using MacroDeck.Plugin.Testing;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;
using NUnit.Framework;

namespace ItaiMarom.AiUsagePlugin.Tests;

[TestFixture]
public sealed class UsageMetricBarStyleTests
{
	private static readonly Guid _connectionId = Guid.Parse("11111111-2222-3333-4444-555555555555");

	private static UiSurface WidgetSurface(object? data)
	{
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Widget,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-tile"),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(data ?? new { })
			}
		};
	}

	private static UiSurface SampleSurface(string? style)
	{
		object data = style is null ? new { } : new { style };
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Preview,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-tile"),
				[UiWidgetSurfaceAttributes.Sample] = JsonSerializer.SerializeToElement(true),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(data)
			}
		};
	}

	private static object BarData(string metric = "rolling") => new { connection = _connectionId.ToString("D"), metric, style = "bar" };

	[Test]
	public void The_style_defaults_to_ring_and_bar_selects_the_meter()
	{
		var ringSurface = WidgetSurface(new { connection = _connectionId.ToString("D"), metric = "rolling" });
		var ringSnapshot = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 30));
		using var ringView = new UiView(ringSurface, UsageTileWidget.BuildView(ringSurface, _ => ringSnapshot).Root);
		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(ringView.Tree.Root, "gauge"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(ringView.Tree.Root, "bar"), Is.Null);
		});

		var barSurface = WidgetSurface(BarData());
		using var barView = new UiView(barSurface, UsageTileWidget.BuildView(barSurface, _ => ringSnapshot).Root);
		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(barView.Tree.Root, "bar"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(barView.Tree.Root, "gauge"), Is.Null);
		});

		var invalidSurface = WidgetSurface(new { connection = _connectionId.ToString("D"), metric = "rolling", style = "unknown" });
		using var invalidView = new UiView(invalidSurface, UsageTileWidget.BuildView(invalidSurface, _ => ringSnapshot).Root);
		Assert.That(UiNodeFind.ById(invalidView.Tree.Root, "gauge"), Is.Not.Null, "an unknown style falls back to the ring");
	}

	[Test]
	public void The_bar_sample_preview_reads_nothing_live()
	{
		var surface = SampleSurface("bar");
		var controller = UsageTileWidget.BuildView(surface, _ => throw new InvalidOperationException("sample must not read snapshots"));
		using var view = new UiView(surface, controller.Root);

		Assert.Multiple(() =>
		{
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("42%"));
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Resets 17:00"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "bar"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge"), Is.Null);
		});
	}

	[Test]
	public void A_percent_metric_shows_the_value_qualifier_bar_reset_and_no_ring()
	{
		var surface = WidgetSurface(BarData());
		var resets = DateTimeOffset.UtcNow.AddHours(2).AddMinutes(15);
		var snapshot = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 30, resetsAt: resets));
		var controller = UsageTileWidget.BuildView(surface, _ => snapshot);
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		var bar = UiNodeFind.ById(view.Tree.Root, "bar")!;
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("30%"));
			Assert.That(texts, Has.Some.EqualTo("used"));
			Assert.That(texts, Has.Some.Contains("Resets in"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge"), Is.Null, "the bar style never draws a ring");
			Assert.That(UiNodeFind.ById(view.Tree.Root, "layout")?.Type, Is.EqualTo("ui.responsive"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "wide"), Is.Not.Null);
			Assert.That(bar.Properties["end"].GetDouble(), Is.EqualTo(0.3));
		});
	}

	[Test]
	public void An_amount_without_a_limit_has_no_bar_and_an_error_shows_no_old_number()
	{
		var surface = WidgetSurface(BarData("balance"));
		ConnectionSnapshot current = Fixtures.Snapshot(
			_connectionId,
			ConnectionStatus.Ok,
			Fixtures.AmountMetric("balance", 12.5m, null, direction: MetricDirection.Remaining));
		var controller = UsageTileWidget.BuildView(surface, _ => current);
		using var view = new UiView(surface, controller.Root);
		Assert.That(UiNodeFind.ById(view.Tree.Root, "bar"), Is.Null);
		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("12.5 USD"));

		current = new ConnectionSnapshot
		{
			ConnectionId = _connectionId,
			ProviderId = "opencode-go",
			ConnectionName = "OpenCode Go",
			Status = ConnectionStatus.Error,
			Failure = FailureCategory.Authentication,
			FailureMessage = "HTTP 401",
			AttemptedAt = DateTimeOffset.UtcNow
		};
		controller.Update();
		Assert.Multiple(() =>
		{
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Sign-in failed"));
			Assert.That(UiText.All(view.Tree.Root), Has.None.EqualTo("12.5 USD"));
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Error"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "bar"), Is.Null);
		});
	}

	[Test]
	public void Stale_and_limit_states_use_data_colours()
	{
		var surface = WidgetSurface(new { connection = _connectionId.ToString("D"), metric = "rolling", style = "bar", accentColor = "#112233" });
		ConnectionSnapshot current = Fixtures.Snapshot(_connectionId, ConnectionStatus.Stale, Fixtures.PercentMetric(percent: 30)) with
		{
			Failure = FailureCategory.Network,
			FetchedAt = DateTimeOffset.UtcNow.AddMinutes(-5)
		};
		var controller = UsageTileWidget.BuildView(surface, _ => current);
		using var view = new UiView(surface, controller.Root);
		Assert.That(UiNodeFind.ById(view.Tree.Root, "bar")!.Properties["endColor"].GetString(), Is.EqualTo("#f59e0b"));
		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Stale"));
		Assert.That(UiText.All(view.Tree.Root), Has.Some.Contains("Last updated"));

		current = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 100, reached: true));
		controller.Update();
		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(view.Tree.Root, "bar")!.Properties["endColor"].GetString(), Is.EqualTo("#ef4444"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "value")!.Properties["color"].GetString(), Is.EqualTo("#ef4444"));
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Limit reached"));
		});
	}

	[Test]
	public void The_metric_configuration_offers_connection_metric_style_pickers_and_appearance()
	{
		var connections = new List<ProviderConnection> { Fixtures.OpenCode(_connectionId, "My Go") };
		var surface = new UiSurface
		{
			Kind = UiSurfaceKinds.Config,
			SessionMode = UiSessionModes.Exclusive,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiConfigSurfaceAttributes.EntryPoint] = JsonSerializer.SerializeToElement("widget-config"),
				[UiConfigSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-tile"),
				[UiConfigSurfaceAttributes.WidgetData] = JsonSerializer.SerializeToElement(new { connection = _connectionId.ToString("D"), metric = "rolling", style = "bar" })
			}
		};

		using var view = new UiView(surface, UsageTileWidget.BuildConfiguration(surface, connections));

		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(view.Tree.Root, "connection"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "metric"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "style"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "accentColor"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "flows"), Is.Not.Null);
		});
	}
}

[TestFixture]
public sealed class UsageOverviewRingsLayoutTests
{
	private static readonly Guid _a = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
	private static readonly Guid _b = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

	private static UiSurface WidgetSurface(object? data)
	{
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Widget,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-board"),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(data ?? new { })
			}
		};
	}

	private static UiSurface SampleSurface(string? layout)
	{
		object data = layout is null ? new { } : new { layout };
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Preview,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-board"),
				[UiWidgetSurfaceAttributes.Sample] = JsonSerializer.SerializeToElement(true),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(data)
			}
		};
	}

	[Test]
	public void Rows_is_the_default_and_rings_selects_the_gauges_grid()
	{
		var snapshot = Fixtures.Snapshot(_a, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 30));
		var rowsSurface = WidgetSurface(new
		{
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling"
		});
		using var rowsView = new UiView(rowsSurface, UsageBoardWidget.BuildView(rowsSurface, _ => snapshot).Root);
		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(rowsView.Tree.Root, "row-0-bar"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(rowsView.Tree.Root, "gauge-0"), Is.Null);
		});

		var ringsSurface = WidgetSurface(new
		{
			layout = "rings",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling"
		});
		using var ringsView = new UiView(ringsSurface, UsageBoardWidget.BuildView(ringsSurface, _ => snapshot).Root);
		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(ringsView.Tree.Root, "gauge-0"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(ringsView.Tree.Root, "row-0-bar"), Is.Null);
		});

		var invalidSurface = WidgetSurface(new
		{
			layout = "unknown",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling"
		});
		using var invalidView = new UiView(invalidSurface, UsageBoardWidget.BuildView(invalidSurface, _ => snapshot).Root);
		Assert.That(UiNodeFind.ById(invalidView.Tree.Root, "row-0-bar"), Is.Not.Null, "an unknown layout falls back to rows");
	}

	[Test]
	public void The_rings_sample_preview_reads_nothing_live_and_shows_four_rings()
	{
		var surface = SampleSurface("rings");
		var controller = UsageBoardWidget.BuildView(surface, _ => throw new InvalidOperationException("sample must not read snapshots"));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("42%"));
			Assert.That(texts, Has.Some.EqualTo("Sample: rolling limit"));
			Assert.That(texts, Has.Some.EqualTo("Sample: credits"));
			Assert.That(texts, Has.None.EqualTo("Selected total (computed)"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-0"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-3"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "grid-row-1"), Is.Not.Null);
		});
	}

	[Test]
	public void An_empty_rings_overview_shows_onboarding_text()
	{
		var surface = WidgetSurface(new { layout = "rings" });
		var controller = UsageBoardWidget.BuildView(surface, _ => null);
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("No gauges yet. Add items in the widget settings."));
	}

	[Test]
	public void Configured_rings_map_their_metrics_and_only_draw_rings_when_a_percentage_exists()
	{
		var surface = WidgetSurface(new
		{
			layout = "rings",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling",
			row2Connection = _b.ToString("D"),
			row2Metric = "balance"
		});
		var resetsAt = DateTimeOffset.UtcNow.AddHours(1).AddMinutes(30);
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Fixtures.Snapshot(_a, ConnectionStatus.Ok, Fixtures.PercentMetric("rolling", "Rolling limit", percent: 30, resetsAt: resetsAt)) with { ConnectionName = "Account A" },
			[_b] = Fixtures.Snapshot(_b, ConnectionStatus.Ok, Fixtures.AmountMetric("balance", 12.5m, null, direction: MetricDirection.Remaining)) with { ConnectionName = "Account B" }
		};
		var controller = UsageBoardWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("30%"));
			Assert.That(texts, Has.Some.EqualTo("Rolling limit"));
			Assert.That(texts, Has.Some.EqualTo("12.5 USD"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-0"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-1"), Is.Null, "no ring for an amount without a percentage");
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-0")!.Properties["level"].GetDouble(), Is.EqualTo(0.3));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "cell-1"), Is.Not.Null);
		});
	}

	[Test]
	public void Rings_accept_up_to_eight_items_in_a_four_column_grid()
	{
		var metrics = Enumerable.Range(1, 8)
			.Select(index => Fixtures.PercentMetric($"m{index}", $"Metric {index}", percent: index * 10))
			.ToArray();
		var snapshot = Fixtures.Snapshot(_a, ConnectionStatus.Ok, metrics);
		var data = new Dictionary<string, object?>
		{
			["layout"] = "rings"
		};
		for (var row = 1; row <= 8; row++)
		{
			data[UsageBoardWidget.ConnectionKey(row)] = _a.ToString("D");
			data[UsageBoardWidget.MetricKey(row)] = $"m{row}";
		}

		var surface = WidgetSurface(data);
		var controller = UsageBoardWidget.BuildView(surface, _ => snapshot);
		using var view = new UiView(surface, controller.Root);

		Assert.Multiple(() =>
		{
			for (var index = 0; index < 8; index++)
			{
				Assert.That(UiNodeFind.ById(view.Tree.Root, $"gauge-{index}"), Is.Not.Null, $"gauge-{index}");
				Assert.That(UiNodeFind.ById(view.Tree.Root, $"cell-{index}"), Is.Not.Null, $"cell-{index}");
			}

			Assert.That(UiNodeFind.ById(view.Tree.Root, "cell-8"), Is.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "grid-row-0"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "grid-row-1"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "grid-row-2"), Is.Null, "eight rings fit two rows of four");
		});
	}

	[Test]
	public void Rings_error_states_show_the_failure_and_stale_gauges_keep_the_marker()
	{
		var surface = WidgetSurface(new
		{
			layout = "rings",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling",
			row2Connection = _b.ToString("D"),
			row2Metric = "rolling"
		});
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Fixtures.Snapshot(_a, ConnectionStatus.Stale, Fixtures.PercentMetric("rolling", "Rolling limit", percent: 88)) with
			{
				ConnectionName = "Account A",
				Failure = FailureCategory.Network,
				FetchedAt = DateTimeOffset.UtcNow.AddMinutes(-5)
			},
			[_b] = new ConnectionSnapshot
			{
				ConnectionId = _b,
				ProviderId = "opencode-go",
				ConnectionName = "Account B",
				Status = ConnectionStatus.Error,
				Failure = FailureCategory.Entitlement,
				FailureMessage = "HTTP 403",
				AttemptedAt = DateTimeOffset.UtcNow
			}
		};
		var controller = UsageBoardWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("88%"));
			Assert.That(texts, Has.Some.Contains("Stale"));
			Assert.That(texts, Has.Some.EqualTo("Not entitled"));
			Assert.That(texts, Has.Some.EqualTo("HTTP 403"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-0")!.Properties["levelColor"].GetString(), Is.EqualTo("#f59e0b"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-1"), Is.Null, "an error gauge never shows an old number or ring");
		});
	}

	[Test]
	public void The_overview_configuration_has_layout_eight_item_pickers_and_appearance()
	{
		var connections = new List<ProviderConnection> { Fixtures.OpenCode(_a, "My Go") };
		var surface = new UiSurface
		{
			Kind = UiSurfaceKinds.Config,
			SessionMode = UiSessionModes.Exclusive,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiConfigSurfaceAttributes.EntryPoint] = JsonSerializer.SerializeToElement("widget-config"),
				[UiConfigSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-board"),
				[UiConfigSurfaceAttributes.WidgetData] = JsonSerializer.SerializeToElement(new { layout = "rings", row1Connection = _a.ToString("D"), row1Metric = "rolling" })
			}
		};

		using var view = new UiView(surface, UsageBoardWidget.BuildConfiguration(surface, connections));

		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(view.Tree.Root, "layout"), Is.Not.Null);
			for (var row = 1; row <= UsageBoardWidget.MaxRows; row++)
			{
				Assert.That(UiNodeFind.ById(view.Tree.Root, UsageBoardWidget.ConnectionKey(row)), Is.Not.Null);
				Assert.That(UiNodeFind.ById(view.Tree.Root, UsageBoardWidget.MetricKey(row)), Is.Not.Null);
			}

			Assert.That(UiNodeFind.ById(view.Tree.Root, "showTotal"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "accentColor"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "flows"), Is.Not.Null);
		});
	}
}

[TestFixture]
public sealed class UsageOverviewGraphLayoutTests
{
	private static readonly Guid _a = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
	private static readonly Guid _b = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
	private static readonly DateTimeOffset _now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
	private static readonly double[] _rollingPoints = [0.1, 0.15, 0.2, 0.625];
	private static readonly double[] _remainingPoints = [0.95, 0.9, 0.85];

	private static UiSurface WidgetSurface(object? data)
	{
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Widget,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-board"),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(data ?? new { })
			}
		};
	}

	private static UiSurface SampleSurface()
	{
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Preview,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-board"),
				[UiWidgetSurfaceAttributes.Sample] = JsonSerializer.SerializeToElement(true),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(new { layout = "graph" })
			}
		};
	}

	private static MetricSnapshot RollingMetric(decimal percent, DateTimeOffset resetsAt, bool reached = false)
	{
		return new MetricSnapshot
		{
			Id = "rolling",
			Label = "Rolling limit",
			Unit = "%",
			PercentUsed = percent,
			PercentIsSupplied = true,
			Direction = MetricDirection.Used,
			WindowLabel = "5-hour window",
			Period = MetricPeriod.RollingFiveHours,
			ResetsAt = resetsAt,
			LimitReached = reached
		};
	}

	private static ConnectionHistory RollingHistory(params (DateTimeOffset At, decimal Percent)[] samples)
	{
		return new ConnectionHistory(
			_a,
			[
				new MetricHistory(
					"rolling",
					"Rolling limit",
					"%",
					[.. samples.Select(sample => new HistorySample(sample.At, null, null, sample.Percent, false))])
			]);
	}

	[Test]
	public void The_graph_sample_preview_draws_four_charts_with_projections()
	{
		var surface = SampleSurface();
		var controller = UsageBoardWidget.BuildView(
			surface,
			_ => throw new InvalidOperationException("sample must not read snapshots"),
			_ => throw new InvalidOperationException("sample must not read history"));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			for (var index = 0; index < 4; index++)
			{
				Assert.That(UiNodeFind.ById(view.Tree.Root, $"chart-{index}"), Is.Not.Null, $"chart-{index}");
				Assert.That(UiNodeFind.ById(view.Tree.Root, $"cell-{index}"), Is.Not.Null, $"cell-{index}");
			}

			Assert.That(texts, Has.Some.EqualTo("Sample: rolling limit"));
			Assert.That(texts, Has.Some.EqualTo("Projected 60% at reset"));
			Assert.That(texts, Has.Some.EqualTo("Projected 72% at reset"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "row-0-bar"), Is.Null);
		});
	}

	[Test]
	public void An_empty_graph_shows_onboarding_text()
	{
		var surface = WidgetSurface(new { layout = "graph" });
		var controller = UsageBoardWidget.BuildView(surface, _ => null, _ => null);
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("No metrics yet. Add items in the widget settings."));
	}

	[Test]
	public void A_used_metric_draws_recorded_history_and_a_labelled_linear_projection()
	{
		// Resets in 3 hours on a 5-hour window: the window started 2 hours ago, so 25% used at
		// 2/5 of the window projects to 25 * 5 / 2 = 62.5% at reset.
		var metric = RollingMetric(25m, _now.AddHours(3));
		var snapshot = Fixtures.Snapshot(_a, ConnectionStatus.Ok, metric) with { FetchedAt = _now };
		var history = RollingHistory((_now.AddMinutes(-90), 10m), (_now.AddMinutes(-60), 15m), (_now.AddMinutes(-30), 20m));
		var surface = WidgetSurface(new
		{
			layout = "graph",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling"
		});
		var controller = UsageBoardWidget.BuildView(surface, _ => snapshot, _ => history, new ManualTimeProvider(_now));
		using var view = new UiView(surface, controller.Root);

		var chart = UiNodeFind.ById(view.Tree.Root, "chart-0");
		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(chart, Is.Not.Null);
			Assert.That(texts, Has.Some.EqualTo("Rolling limit"));
			Assert.That(texts, Has.Some.EqualTo("25% used"));
			Assert.That(texts, Has.Some.EqualTo("Projected 62.5% at reset"));
			Assert.That(texts, Has.Some.Contains("Resets in 3h"));
			var points = chart!.Properties["points"].EnumerateArray().Select(point => point.GetDouble()).ToList();
			Assert.That(points, Is.EqualTo(_rollingPoints).Within(0.0001));
		});
	}

	[Test]
	public void A_remaining_metric_charts_its_supplied_remaining_fraction_without_a_projection()
	{
		var metric = new MetricSnapshot
		{
			Id = "balance",
			Label = "Balance",
			Value = 80m,
			Limit = 100m,
			Unit = "USD",
			Currency = "USD",
			Direction = MetricDirection.Remaining,
			WindowLabel = "Monthly",
			Period = MetricPeriod.Monthly,
			ResetsAt = _now.AddDays(10)
		};
		var snapshot = Fixtures.Snapshot(_a, ConnectionStatus.Ok, metric) with { FetchedAt = _now };
		var history = new ConnectionHistory(
			_a,
			[
				new MetricHistory(
					"balance",
					"Balance",
					"USD",
					[
						new HistorySample(_now.AddHours(-2), 95m, 100m, null, false),
						new HistorySample(_now.AddHours(-1), 90m, 100m, null, false),
						new HistorySample(_now, 85m, 100m, null, false)
					])
			]);
		var surface = WidgetSurface(new
		{
			layout = "graph",
			row1Connection = _a.ToString("D"),
			row1Metric = "balance"
		});
		var controller = UsageBoardWidget.BuildView(surface, _ => snapshot, _ => history, new ManualTimeProvider(_now));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		var chart = UiNodeFind.ById(view.Tree.Root, "chart-0");
		Assert.Multiple(() =>
		{
			Assert.That(chart, Is.Not.Null);
			Assert.That(texts, Has.Some.EqualTo("80 of 100 USD remaining"));
			Assert.That(texts, Has.None.Contains("Projected"));
			var points = chart!.Properties["points"].EnumerateArray().Select(point => point.GetDouble()).ToList();
			Assert.That(points, Is.EqualTo(_remainingPoints).Within(0.0001));
		});
	}

	[Test]
	public void Stale_hides_the_projection_and_error_replaces_the_chart()
	{
		var metric = RollingMetric(25m, _now.AddHours(3));
		ConnectionSnapshot current = Fixtures.Snapshot(_a, ConnectionStatus.Stale, metric) with
		{
			FetchedAt = _now.AddMinutes(-5),
			Failure = FailureCategory.Network
		};
		var history = RollingHistory((_now.AddMinutes(-90), 10m), (_now.AddMinutes(-60), 15m), (_now.AddMinutes(-30), 20m));
		var surface = WidgetSurface(new
		{
			layout = "graph",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling"
		});
		var controller = UsageBoardWidget.BuildView(surface, _ => current, _ => history, new ManualTimeProvider(_now));
		using var view = new UiView(surface, controller.Root);
		Assert.Multiple(() =>
		{
			Assert.That(UiText.All(view.Tree.Root), Has.Some.Contains("Stale"));
			Assert.That(UiText.All(view.Tree.Root), Has.None.Contains("Projected"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "chart-0")!.Properties["color"].GetString(), Is.EqualTo("#f59e0b"));
		});

		current = new ConnectionSnapshot
		{
			ConnectionId = _a,
			ProviderId = "opencode-go",
			ConnectionName = "OpenCode Go",
			Status = ConnectionStatus.Error,
			Failure = FailureCategory.Authentication,
			FailureMessage = "HTTP 401",
			AttemptedAt = _now
		};
		controller.Update();
		Assert.Multiple(() =>
		{
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Sign-in failed"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "chart-0"), Is.Null);
			Assert.That(UiText.All(view.Tree.Root), Has.None.EqualTo("25% used"));
		});
	}

	[Test]
	public void A_metric_without_a_percentage_shows_a_placeholder_instead_of_a_chart()
	{
		var metric = Fixtures.AmountMetric("balance", 12.5m, null, direction: MetricDirection.Remaining);
		var snapshot = Fixtures.Snapshot(_a, ConnectionStatus.Ok, metric) with { FetchedAt = _now };
		var surface = WidgetSurface(new
		{
			layout = "graph",
			row1Connection = _a.ToString("D"),
			row1Metric = "balance"
		});
		var controller = UsageBoardWidget.BuildView(surface, _ => snapshot, _ => null, new ManualTimeProvider(_now));
		using var view = new UiView(surface, controller.Root);

		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(view.Tree.Root, "chart-0"), Is.Null);
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("No percentage to chart"));
		});
	}
}

[TestFixture]
public sealed class UsageForecastTests
{
	private static readonly DateTimeOffset _now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

	private static MetricSnapshot Metric(
		MetricPeriod period,
		decimal percent,
		DateTimeOffset? resetsAt,
		MetricDirection direction = MetricDirection.Used)
	{
		return new MetricSnapshot
		{
			Id = "m",
			Label = "Metric",
			Unit = "%",
			PercentUsed = percent,
			Direction = direction,
			Period = period,
			ResetsAt = resetsAt
		};
	}

	[Test]
	public void Window_starts_follow_the_documented_period_lengths()
	{
		var reset = new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero);
		Assert.Multiple(() =>
		{
			Assert.That(UsageForecast.PeriodStart(reset, MetricPeriod.Hourly), Is.EqualTo(reset.AddHours(-1)));
			Assert.That(UsageForecast.PeriodStart(reset, MetricPeriod.RollingFiveHours), Is.EqualTo(reset.AddHours(-5)));
			Assert.That(UsageForecast.PeriodStart(reset, MetricPeriod.Daily), Is.EqualTo(reset.AddDays(-1)));
			Assert.That(UsageForecast.PeriodStart(reset, MetricPeriod.Weekly), Is.EqualTo(reset.AddDays(-7)));
			Assert.That(UsageForecast.PeriodStart(reset, MetricPeriod.Monthly), Is.EqualTo(reset.AddMonths(-1)));
			Assert.That(UsageForecast.PeriodStart(reset, MetricPeriod.None), Is.Null);
		});
	}

	[Test]
	public void Projection_is_percent_times_total_over_elapsed_for_used_metrics_only()
	{
		// 5-hour window resetting at 15:00 starts at 10:00; at 12:00 two of five hours elapsed.
		var rolling = Metric(MetricPeriod.RollingFiveHours, 40m, _now.AddHours(3));
		var projection = UsageForecast.Project(rolling, _now);
		Assert.That(projection, Is.Not.Null);
		Assert.Multiple(() =>
		{
			Assert.That(projection!.ProjectedPercent, Is.EqualTo(100d).Within(0.0001));
			Assert.That(projection.ElapsedFraction, Is.EqualTo(0.4).Within(0.0001));
			Assert.That(projection.ReachesLimit, Is.True);
		});

		// Weekly: reset in 3.5 days started 3.5 days ago, so 50% projects to 100%.
		var weekly = Metric(MetricPeriod.Weekly, 50m, _now.AddDays(3.5));
		Assert.That(UsageForecast.Project(weekly, _now)!.ProjectedPercent, Is.EqualTo(100d).Within(0.0001));

		Assert.That(UsageForecast.Project(Metric(MetricPeriod.RollingFiveHours, 40m, _now.AddHours(3), MetricDirection.Remaining), _now), Is.Null);
		Assert.That(UsageForecast.Project(Metric(MetricPeriod.None, 40m, _now.AddHours(3)), _now), Is.Null);
		Assert.That(UsageForecast.Project(Metric(MetricPeriod.RollingFiveHours, 40m, _now.AddHours(-1)), _now), Is.Null);
		Assert.That(UsageForecast.Project(Metric(MetricPeriod.RollingFiveHours, 40m, null), _now), Is.Null);
	}

	[Test]
	public void OpenCodeGo_metrics_carry_their_documented_periods()
	{
		using var document = JsonDocument.Parse(Fixtures.GoUsageBody);
		var result = OpenCodeGoProvider.ParseUsage(document.RootElement);
		Assert.That(result.Succeeded, Is.True);
		var periods = result.Metrics.ToDictionary(metric => metric.Id, metric => metric.Period);
		Assert.Multiple(() =>
		{
			Assert.That(periods["rolling"], Is.EqualTo(MetricPeriod.RollingFiveHours));
			Assert.That(periods["weekly"], Is.EqualTo(MetricPeriod.Weekly));
			Assert.That(periods["monthly"], Is.EqualTo(MetricPeriod.Monthly));
		});
	}
}
